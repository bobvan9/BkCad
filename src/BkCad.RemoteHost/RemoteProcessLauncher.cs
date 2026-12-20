using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace BkCad.RemoteHost;

internal interface IRemoteProcess : IDisposable
{
    int Id { get; }
    bool HasExited { get; }
    int? ExitCode { get; }
    void Kill();
    bool WaitForExit(int milliseconds);
}

internal interface IRemoteProcessLauncher
{
    int GetActiveSessionId();
    IRemoteProcess? LaunchServer(string exePath, string workingDir, int sessionId);
    string? ReadId(string exePath, string workingDir);
}

internal sealed class WindowsRemoteProcessLauncher : IRemoteProcessLauncher
{
    private const uint TH32CS_SNAPPROCESS = 0x00000002;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const uint PROCESS_QUERY_INFORMATION = 0x0400;
    private const uint TOKEN_ALL_ACCESS = 0xF01FF;
    private const uint TOKEN_ADJUST_PRIVILEGES = 0x0020;
    private const uint TOKEN_QUERY = 0x0008;
    private const uint SE_PRIVILEGE_ENABLED = 0x00000002;
    private const int WTS_ACTIVE = 0;
    private const uint DETACHED_PROCESS = 0x00000008;
    private const int STARTF_USESHOWWINDOW = 0x00000001;
    private const uint WAIT_TIMEOUT = 0x00000102;
    private const uint STILL_ACTIVE = 259;
    private const int SW_HIDE = 0;

    public int GetActiveSessionId()
    {
        try
        {
            if (WTSEnumerateSessionsW(IntPtr.Zero, 0, 1, out IntPtr buffer, out int count))
            {
                try
                {
                    int stride = Marshal.SizeOf<WTS_SESSION_INFOW>();
                    int console = 0;
                    for (int i = 0; i < count; i++)
                    {
                        var info = Marshal.PtrToStructure<WTS_SESSION_INFOW>(IntPtr.Add(buffer, i * stride));
                        if (info.SessionId <= 0) continue;
                        if (info.State == WTS_ACTIVE && info.SessionId == ConsoleSessionId()) return info.SessionId;
                        if (info.State == WTS_ACTIVE && console == 0) console = info.SessionId;
                    }
                    if (console != 0) return console;
                }
                finally
                {
                    WTSFreeMemory(buffer);
                }
            }
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
        {
        }
        int fallback = ConsoleSessionId();
        return fallback > 0 ? fallback : 0;
    }

    private static int ConsoleSessionId()
    {
        uint id = WTSGetActiveConsoleSessionId();
        if (id == 0xFFFFFFFF || id == 0) return 0;
        return (int)id;
    }

    public IRemoteProcess? LaunchServer(string exePath, string workingDir, int sessionId)
    {
        string command = CommandLine.Quote(exePath) + " --server";
        IntPtr token = OpenSessionToken(sessionId);
        if (token != IntPtr.Zero)
        {
            try
            {
                if (CreateProcessInSession(token, command, workingDir, out NativeProcess process))
                    return process;
            }
            finally
            {
                CloseHandle(token);
            }
        }
        if (!WindowsIdentity.GetCurrent().IsSystem)
        {
            var info = new ProcessStartInfo(exePath, "--server")
            {
                WorkingDirectory = workingDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            try
            {
                Process? child = Process.Start(info);
                if (child != null) return new ManagedProcess(child);
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
            {
            }
        }
        return null;
    }

    public string? ReadId(string exePath, string workingDir)
    {
        try
        {
            var info = new ProcessStartInfo(exePath, "--get-id")
            {
                WorkingDirectory = workingDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using Process? child = Process.Start(info);
            if (child == null) return null;
            Task<string> stdout = child.StandardOutput.ReadToEndAsync();
            Task<string> stderr = child.StandardError.ReadToEndAsync();
            if (!child.WaitForExit(8000))
            {
                try { child.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                return null;
            }
            string output = stdout.GetAwaiter().GetResult();
            _ = stderr.Wait(200);
            foreach (string raw in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Reverse())
            {
                string line = raw.Trim();
                if (line.Length is < 6 or > 15) continue;
                bool digits = true;
                foreach (char ch in line)
                {
                    if (!char.IsAsciiDigit(ch)) { digits = false; break; }
                }
                if (digits) return line;
            }
            return null;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static IntPtr OpenSessionToken(int sessionId)
    {
        EnablePrivilege("SeDebugPrivilege");
        EnablePrivilege("SeAssignPrimaryTokenPrivilege");
        uint pid = FindSessionProcess(sessionId, "winlogon.exe");
        if (pid == 0) pid = FindSessionProcess(sessionId, "sihost.exe");
        if (pid == 0) return IntPtr.Zero;
        IntPtr process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (process == IntPtr.Zero) process = OpenProcess(PROCESS_QUERY_INFORMATION, false, pid);
        if (process == IntPtr.Zero) return IntPtr.Zero;
        try
        {
            return OpenProcessToken(process, TOKEN_ALL_ACCESS, out IntPtr token) ? token : IntPtr.Zero;
        }
        finally
        {
            CloseHandle(process);
        }
    }

    private static uint FindSessionProcess(int sessionId, string exeName)
    {
        IntPtr snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snapshot == IntPtr.Zero || snapshot == new IntPtr(-1)) return 0;
        try
        {
            var entry = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
            if (!Process32FirstW(snapshot, ref entry)) return 0;
            do
            {
                if (!string.Equals(entry.szExeFile, exeName, StringComparison.OrdinalIgnoreCase)) continue;
                if (ProcessIdToSessionId(entry.th32ProcessID, out uint sid) && sid == (uint)sessionId)
                    return entry.th32ProcessID;
            } while (Process32NextW(snapshot, ref entry));
        }
        finally
        {
            CloseHandle(snapshot);
        }
        return 0;
    }

    private static bool CreateProcessInSession(IntPtr token, string command, string workingDir, out NativeProcess process)
    {
        process = null!;
        var startup = new STARTUPINFOW
        {
            cb = Marshal.SizeOf<STARTUPINFOW>(),
            dwFlags = STARTF_USESHOWWINDOW,
            wShowWindow = SW_HIDE,
        };
        var cmd = new StringBuilder(command, command.Length + 1);
        if (!CreateProcessAsUserW(token, null, cmd, IntPtr.Zero, IntPtr.Zero, false, DETACHED_PROCESS,
                IntPtr.Zero, workingDir, ref startup, out PROCESS_INFORMATION info))
            return false;
        CloseHandle(info.hThread);
        process = new NativeProcess(info.hProcess, info.dwProcessId);
        return true;
    }

    private static void EnablePrivilege(string name)
    {
        if (!OpenProcessToken(GetCurrentProcess(), TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out IntPtr token))
            return;
        try
        {
            if (!LookupPrivilegeValueW(null, name, out LUID luid)) return;
            var privileges = new TOKEN_PRIVILEGES
            {
                PrivilegeCount = 1,
                Luid = luid,
                Attributes = SE_PRIVILEGE_ENABLED,
            };
            AdjustTokenPrivileges(token, false, ref privileges, 0, IntPtr.Zero, IntPtr.Zero);
        }
        finally
        {
            CloseHandle(token);
        }
    }

    private sealed class NativeProcess : IRemoteProcess
    {
        private IntPtr _handle;
        private readonly int _id;

        public NativeProcess(IntPtr handle, int id)
        {
            _handle = handle;
            _id = id;
        }

        public int Id => _id;

        public bool HasExited
        {
            get
            {
                IntPtr handle = _handle;
                if (handle == IntPtr.Zero) return true;
                return WaitForSingleObject(handle, 0) == 0;
            }
        }

        public int? ExitCode
        {
            get
            {
                IntPtr handle = _handle;
                if (handle == IntPtr.Zero || !GetExitCodeProcess(handle, out uint code)) return null;
                return code == STILL_ACTIVE ? null : (int)code;
            }
        }

        public void Kill()
        {
            IntPtr handle = _handle;
            if (handle != IntPtr.Zero) TerminateProcess(handle, 1);
        }

        public bool WaitForExit(int milliseconds)
        {
            IntPtr handle = _handle;
            return handle == IntPtr.Zero || WaitForSingleObject(handle, (uint)Math.Max(0, milliseconds)) == 0;
        }

        public void Dispose()
        {
            IntPtr handle = Interlocked.Exchange(ref _handle, IntPtr.Zero);
            if (handle != IntPtr.Zero) CloseHandle(handle);
        }
    }

    private sealed class ManagedProcess : IRemoteProcess
    {
        private readonly Process _process;

        public ManagedProcess(Process process) => _process = process;

        public int Id => _process.Id;

        public bool HasExited
        {
            get
            {
                try { return _process.HasExited; }
                catch (InvalidOperationException) { return true; }
            }
        }

        public int? ExitCode
        {
            get
            {
                try { return _process.HasExited ? _process.ExitCode : null; }
                catch (InvalidOperationException) { return null; }
            }
        }

        public void Kill()
        {
            try { _process.Kill(entireProcessTree: true); }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException) { }
        }

        public bool WaitForExit(int milliseconds)
        {
            try { return _process.WaitForExit(Math.Max(0, milliseconds)); }
            catch (InvalidOperationException) { return true; }
        }

        public void Dispose() => _process.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WTS_SESSION_INFOW
    {
        public int SessionId;
        public IntPtr pWinStationName;
        public int State;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32W
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct STARTUPINFOW
    {
        public int cb;
        public IntPtr lpReserved;
        public IntPtr lpDesktop;
        public IntPtr lpTitle;
        public int dwX;
        public int dwY;
        public int dwXSize;
        public int dwYSize;
        public int dwXCountChars;
        public int dwYCountChars;
        public int dwFillAttribute;
        public int dwFlags;
        public short wShowWindow;
        public short cbReserved2;
        public IntPtr lpReserved2;
        public IntPtr hStdInput;
        public IntPtr hStdOutput;
        public IntPtr hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public int dwProcessId;
        public int dwThreadId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TOKEN_PRIVILEGES
    {
        public uint PrivilegeCount;
        public LUID Luid;
        public uint Attributes;
    }

    [DllImport("wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSEnumerateSessionsW(IntPtr server, int reserved, int version, out IntPtr info, out int count);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr memory);

    [DllImport("kernel32.dll")]
    private static extern uint WTSGetActiveConsoleSessionId();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", EntryPoint = "Process32FirstW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32FirstW(IntPtr snapshot, ref PROCESSENTRY32W entry);

    [DllImport("kernel32.dll", EntryPoint = "Process32NextW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32NextW(IntPtr snapshot, ref PROCESSENTRY32W entry);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ProcessIdToSessionId(uint processId, out uint sessionId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint processId);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [DllImport("advapi32.dll", EntryPoint = "CreateProcessAsUserW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcessAsUserW(
        IntPtr token, string? applicationName, [In, Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder commandLine,
        IntPtr processAttributes, IntPtr threadAttributes, [MarshalAs(UnmanagedType.Bool)] bool inheritHandles,
        uint creationFlags, IntPtr environment, string? currentDirectory, ref STARTUPINFOW startupInfo,
        out PROCESS_INFORMATION processInformation);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LookupPrivilegeValueW(string? system, string name, out LUID luid);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AdjustTokenPrivileges(IntPtr token, [MarshalAs(UnmanagedType.Bool)] bool disableAll,
        ref TOKEN_PRIVILEGES newState, int bufferLength, IntPtr previousState, IntPtr returnLength);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetExitCodeProcess(IntPtr process, out uint exitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateProcess(IntPtr process, uint exitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
