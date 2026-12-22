using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace BkCad.UpdateHost;

internal interface IInteractiveProcess : IDisposable
{
    int Id { get; }
    bool HasExited { get; }
    int? ExitCode { get; }
    void Kill();
    bool WaitForExit(int milliseconds);
}

/// <summary>
/// Starts a process in the signed-in user's desktop session. The update service
/// runs as LocalSystem in session 0, so showing the update notice or relaunching
/// the app after a silent MSI install has to cross into the interactive session
/// with the user's own token.
/// </summary>
internal static class InteractiveLauncher
{
    public static IInteractiveProcess? Launch(string exePath, string arguments, string workingDirectory,
        Action<string>? log = null)
    {
        int currentSession = Process.GetCurrentProcess().SessionId;
        bool elevated = IsElevated();
        if (currentSession > 0 && !elevated)
        {
            try
            {
                var psi = new ProcessStartInfo(exePath, arguments)
                {
                    WorkingDirectory = workingDirectory,
                    UseShellExecute = false,
                };
                Process? child = Process.Start(psi);
                if (child != null) return new ManagedProcess(child);
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
            {
                log?.Invoke("could not start process in the current session: " + ex.Message);
            }
        }

        int sessionId = currentSession > 0 ? currentSession : ActiveSessionId();
        if (sessionId <= 0)
        {
            log?.Invoke("no interactive user session is active.");
            return null;
        }
        string command = arguments.Length > 0
            ? CommandLine.Quote(exePath) + " " + arguments
            : CommandLine.Quote(exePath);
        IntPtr token = OpenSessionToken(sessionId);
        if (token != IntPtr.Zero)
        {
            try
            {
                if (CreateProcessInSession(token, command, workingDirectory, out NativeProcess process, out int error))
                    return process;
                log?.Invoke($"could not start the process in session {sessionId} (error {error}).");
            }
            finally
            {
                CloseHandle(token);
            }
        }
        else
        {
            log?.Invoke($"could not open the user token for session {sessionId} (error {Marshal.GetLastWin32Error()}).");
        }
        if (currentSession > 0 && elevated)
        {
            // Elevated fallback (for example UAC-elevated /passive MSI): keep the app usable
            // even when the unelevated explorer token cannot be opened.
            try
            {
                var psi = new ProcessStartInfo(exePath, arguments)
                {
                    WorkingDirectory = workingDirectory,
                    UseShellExecute = false,
                };
                Process? child = Process.Start(psi);
                if (child != null) return new ManagedProcess(child);
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
            {
                log?.Invoke("could not start process in the current session: " + ex.Message);
            }
        }
        return null;
    }

    private static bool IsElevated()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    private static int ActiveSessionId()
    {
        try
        {
            if (WTSEnumerateSessionsW(IntPtr.Zero, 0, 1, out IntPtr buffer, out int count))
            {
                try
                {
                    int stride = Marshal.SizeOf<WTS_SESSION_INFOW>();
                    int active = 0;
                    uint consoleId = WTSGetActiveConsoleSessionId();
                    for (int i = 0; i < count; i++)
                    {
                        var info = Marshal.PtrToStructure<WTS_SESSION_INFOW>(IntPtr.Add(buffer, i * stride));
                        if (info.SessionId <= 0 || info.State != WTS_ACTIVE) continue;
                        if (info.SessionId == (int)consoleId) return info.SessionId;
                        if (active == 0) active = info.SessionId;
                    }
                    if (active != 0) return active;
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
        uint fallback = WTSGetActiveConsoleSessionId();
        return fallback == 0xFFFFFFFF || fallback == 0 ? 0 : (int)fallback;
    }

    private static IntPtr OpenSessionToken(int sessionId)
    {
        EnablePrivilege("SeDebugPrivilege");
        EnablePrivilege("SeAssignPrimaryTokenPrivilege");
        EnablePrivilege("SeIncreaseQuotaPrivilege");
        EnablePrivilege("SeTcbPrivilege");
        uint pid = FindSessionProcess(sessionId, "explorer.exe");
        if (pid != 0)
        {
            IntPtr process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (process == IntPtr.Zero) process = OpenProcess(PROCESS_QUERY_INFORMATION, false, pid);
            if (process != IntPtr.Zero)
            {
                try
                {
                    if (OpenProcessToken(process, TOKEN_DUPLICATE | TOKEN_QUERY | TOKEN_ASSIGN_PRIMARY, out IntPtr token))
                        return token;
                }
                finally
                {
                    CloseHandle(process);
                }
            }
        }
        if (WTSQueryUserToken((uint)sessionId, out IntPtr userToken))
            return userToken;
        return IntPtr.Zero;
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

    private static bool CreateProcessInSession(IntPtr token, string command, string workingDirectory,
        out NativeProcess process, out int error)
    {
        process = null!;
        error = 0;
        if (!DuplicateTokenEx(token, TOKEN_ALL_ACCESS, IntPtr.Zero, SecurityImpersonation, TokenPrimary, out IntPtr primary))
        {
            error = Marshal.GetLastWin32Error();
            if (!DuplicateTokenEx(token, TOKEN_ASSIGN_PRIMARY | TOKEN_DUPLICATE | TOKEN_QUERY, IntPtr.Zero,
                    SecurityImpersonation, TokenPrimary, out primary))
            {
                error = Marshal.GetLastWin32Error();
                return false;
            }
        }
        IntPtr env = IntPtr.Zero;
        IntPtr desktop = Marshal.StringToHGlobalUni(@"winsta0\default");
        try
        {
            bool hasEnv = CreateEnvironmentBlock(out env, primary, false);
            uint flags = hasEnv ? CREATE_UNICODE_ENVIRONMENT : 0;
            var startup = new STARTUPINFOW
            {
                cb = Marshal.SizeOf<STARTUPINFOW>(),
                lpDesktop = desktop,
                dwFlags = STARTF_USESHOWWINDOW,
                wShowWindow = SW_SHOWNORMAL,
            };
            var cmd = new StringBuilder(command, command.Length + 1);
            if (!CreateProcessAsUserW(primary, null, cmd, IntPtr.Zero, IntPtr.Zero, false, flags,
                    env, workingDirectory, ref startup, out PROCESS_INFORMATION info))
            {
                error = Marshal.GetLastWin32Error();
                return false;
            }
            CloseHandle(info.hThread);
            process = new NativeProcess(info.hProcess, info.dwProcessId);
            return true;
        }
        finally
        {
            if (env != IntPtr.Zero) DestroyEnvironmentBlock(env);
            Marshal.FreeHGlobal(desktop);
            CloseHandle(primary);
        }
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

    private sealed class NativeProcess : IInteractiveProcess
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

    private sealed class ManagedProcess : IInteractiveProcess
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

    private const uint TH32CS_SNAPPROCESS = 0x00000002;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const uint PROCESS_QUERY_INFORMATION = 0x0400;
    private const uint TOKEN_ALL_ACCESS = 0xF01FF;
    private const uint TOKEN_ASSIGN_PRIMARY = 0x0001;
    private const uint TOKEN_DUPLICATE = 0x0002;
    private const uint TOKEN_ADJUST_PRIVILEGES = 0x0020;
    private const uint TOKEN_QUERY = 0x0008;
    private const uint SE_PRIVILEGE_ENABLED = 0x00000002;
    private const int SecurityImpersonation = 2;
    private const int TokenPrimary = 1;
    private const int WTS_ACTIVE = 0;
    private const int STARTF_USESHOWWINDOW = 0x00000001;
    private const short SW_SHOWNORMAL = 1;
    private const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;
    private const uint STILL_ACTIVE = 259;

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

    [DllImport("wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSQueryUserToken(uint sessionId, out IntPtr token);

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

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DuplicateTokenEx(IntPtr existingToken, uint access, IntPtr tokenAttributes,
        int impersonationLevel, int tokenType, out IntPtr newToken);

    [DllImport("userenv.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateEnvironmentBlock(out IntPtr environment, IntPtr token,
        [MarshalAs(UnmanagedType.Bool)] bool inherit);

    [DllImport("userenv.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyEnvironmentBlock(IntPtr environment);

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
