using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;

namespace BkCad.TunnelHost;

internal sealed class ScmException : Exception
{
    public int Win32Error { get; }

    public ScmException(string message, int win32Error = 0) : base(message)
    {
        Win32Error = win32Error;
    }
}

internal sealed record ServiceRecord(
    string Name, string ImagePath, string State, int ProcessId, int Win32ExitCode, int ServiceSpecificExitCode);

internal sealed record ServiceFailureAction(uint Type, TimeSpan Delay)
{
    public const uint Restart = 1;
}

internal sealed record ServiceFailurePolicy(TimeSpan ResetPeriod, IReadOnlyList<ServiceFailureAction> Actions);

internal sealed record ServiceSpec(
    string Name, string DisplayName, string Description, string ImagePath, uint StartType, string[] Dependencies,
    bool DelayedAutoStart = false, ServiceFailurePolicy? FailureActions = null);

internal interface IScm : IDisposable
{
    ServiceRecord? Query(string name);
    IReadOnlyList<ServiceRecord> Enumerate(string namePrefix);
    void Create(ServiceSpec spec);
    void Configure(string name, bool delayedAutoStart, ServiceFailurePolicy? failureActions);
    void Delete(string name);
    void Start(string name, TimeSpan timeout);
    void Stop(string name, TimeSpan timeout);
}

internal static class ServiceStates
{
    public const uint Stopped = 1;
    public const uint StartPending = 2;
    public const uint StopPending = 3;
    public const uint Running = 4;
    public const uint ContinuePending = 5;
    public const uint PausePending = 6;
    public const uint Paused = 7;

    public const uint AutoStart = 2;

    public static string ToProtocol(uint state) => state switch
    {
        Stopped => BkCad.Tunnel.TunnelStates.Stopped,
        StartPending => BkCad.Tunnel.TunnelStates.StartPending,
        StopPending => BkCad.Tunnel.TunnelStates.StopPending,
        Running => BkCad.Tunnel.TunnelStates.Running,
        ContinuePending or PausePending or Paused => BkCad.Tunnel.TunnelStates.Paused,
        _ => BkCad.Tunnel.TunnelStates.Unknown,
    };
}

internal sealed class WindowsScm : IScm
{
    private const uint SC_MANAGER_ALL_ACCESS = 0xF003F;
    private const uint SC_MANAGER_CONNECT = 0x0001;
    private const uint SC_MANAGER_ENUMERATE_SERVICE = 0x0004;
    private const uint SERVICE_QUERY_CONFIG = 0x0001;
    private const uint SERVICE_CHANGE_CONFIG = 0x0002;
    private const uint SERVICE_QUERY_STATUS = 0x0004;
    private const uint SERVICE_START = 0x0010;
    private const uint SERVICE_STOP = 0x0020;
    private const uint SERVICE_ALL_ACCESS = 0xF01FF;
    private const uint SERVICE_DELETE = 0x00010000;

    private const uint SERVICE_WIN32_OWN_PROCESS = 0x10;
    private const uint SERVICE_ERROR_NORMAL = 0x1;
    private const uint SERVICE_CONTROL_STOP = 0x1;
    private const uint SERVICE_CONTROL_SHUTDOWN = 0x5;
    private const uint SERVICE_CONFIG_DESCRIPTION = 1;
    private const uint SERVICE_CONFIG_FAILURE_ACTIONS = 2;
    private const uint SERVICE_CONFIG_DELAYED_AUTO_START_INFO = 3;
    private const uint SERVICE_CONFIG_FAILURE_ACTIONS_FLAG = 4;
    private const uint SERVICE_CONFIG_SERVICE_SID_INFO = 5;
    private const uint SERVICE_SID_TYPE_UNRESTRICTED = 1;
    private const int SC_STATUS_PROCESS_INFO = 0;

    private const int ERROR_SERVICE_ALREADY_RUNNING = 1056;
    private const int ERROR_SERVICE_DOES_NOT_EXIST = 1060;
    private const int ERROR_SERVICE_CANNOT_ACCEPT_CTRL = 1061;
    private const int ERROR_SERVICE_NOT_ACTIVE = 1062;
    private const int ERROR_SERVICE_MARKED_FOR_DELETE = 1072;
    private const int ERROR_INSUFFICIENT_BUFFER = 122;

    private readonly uint _managerAccess;

    public WindowsScm() : this(SC_MANAGER_ALL_ACCESS)
    {
    }

    private WindowsScm(uint managerAccess)
    {
        _managerAccess = managerAccess;
    }

    // Least-privilege handle for unprivileged callers (the installer UI sequence) that only
    // enumerate and query tunnel services: connect + enumerate are granted to standard users,
    // while full-access opens require elevation.
    public static WindowsScm ReadOnly() => new(SC_MANAGER_CONNECT | SC_MANAGER_ENUMERATE_SERVICE);

    public void Dispose()
    {
    }

    public ServiceRecord? Query(string name)
    {
        IntPtr scm = OpenScm();
        try
        {
            IntPtr svc = OpenServiceW(scm, name, SERVICE_QUERY_STATUS | SERVICE_QUERY_CONFIG);
            if (svc == IntPtr.Zero)
            {
                int err = Marshal.GetLastWin32Error();
                if (err is ERROR_SERVICE_DOES_NOT_EXIST or ERROR_SERVICE_MARKED_FOR_DELETE) return null;
                throw Error($"OpenService({name})", err);
            }
            try
            {
                var status = QueryStatusProcess(svc);
                string imagePath = QueryImagePath(svc);
                return new ServiceRecord(
                    name, imagePath, ServiceStates.ToProtocol(status.CurrentState),
                    (int)status.ProcessId, (int)status.Win32ExitCode, (int)status.ServiceSpecificExitCode);
            }
            finally
            {
                CloseServiceHandle(svc);
            }
        }
        finally
        {
            CloseServiceHandle(scm);
        }
    }

    public IReadOnlyList<ServiceRecord> Enumerate(string namePrefix)
    {
        var names = new List<string>();
        try
        {
            using RegistryKey? services = RegistryKey
                .OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)
                .OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
            if (services != null)
            {
                foreach (string sub in services.GetSubKeyNames())
                {
                    if (sub.StartsWith(namePrefix, StringComparison.OrdinalIgnoreCase))
                        names.Add(sub);
                }
            }
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            throw new ScmException("Enumerate services failed: " + ex.Message);
        }
        var records = new List<ServiceRecord>();
        foreach (string name in names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
        {
            ServiceRecord? record = Query(name);
            if (record != null)
                records.Add(record);
        }
        return records;
    }

    public void Create(ServiceSpec spec)
    {
        IntPtr scm = OpenScm();
        try
        {
            string? dependencies = spec.Dependencies.Length == 0
                ? null
                : string.Join("\0", spec.Dependencies) + "\0";
            IntPtr svc = IntPtr.Zero;
            int err = 0;
            for (int attempt = 0; attempt < 50; attempt++)
            {
                svc = CreateServiceW(scm, spec.Name, spec.DisplayName, SERVICE_ALL_ACCESS,
                    SERVICE_WIN32_OWN_PROCESS, spec.StartType, SERVICE_ERROR_NORMAL,
                    spec.ImagePath, null, IntPtr.Zero, dependencies, null, null);
                if (svc != IntPtr.Zero) break;
                err = Marshal.GetLastWin32Error();
                if (err != ERROR_SERVICE_MARKED_FOR_DELETE) break;
                Thread.Sleep(100);
            }
            if (svc == IntPtr.Zero) throw Error($"CreateService({spec.Name})", err);
            try
            {
                var sid = new SERVICE_SID_INFO { serviceSidType = SERVICE_SID_TYPE_UNRESTRICTED };
                if (!ChangeServiceConfig2Sid(svc, SERVICE_CONFIG_SERVICE_SID_INFO, ref sid))
                    throw Error($"ChangeServiceConfig2(SidInfo, {spec.Name})", Marshal.GetLastWin32Error());
                IntPtr descText = Marshal.StringToHGlobalUni(spec.Description);
                try
                {
                    var desc = new SERVICE_DESCRIPTION { lpDescription = descText };
                    if (!ChangeServiceConfig2Desc(svc, SERVICE_CONFIG_DESCRIPTION, ref desc))
                        throw Error($"ChangeServiceConfig2(Description, {spec.Name})", Marshal.GetLastWin32Error());
                }
                finally
                {
                    Marshal.FreeHGlobal(descText);
                }
                ApplyHardening(svc, spec.Name, spec.DelayedAutoStart, spec.FailureActions);
            }
            finally
            {
                CloseServiceHandle(svc);
            }
        }
        finally
        {
            CloseServiceHandle(scm);
        }
    }

    public void Configure(string name, bool delayedAutoStart, ServiceFailurePolicy? failureActions)
    {
        IntPtr scm = OpenScm();
        try
        {
            IntPtr svc = OpenServiceW(scm, name, SERVICE_CHANGE_CONFIG | SERVICE_START);
            if (svc == IntPtr.Zero)
            {
                int err = Marshal.GetLastWin32Error();
                if (err is ERROR_SERVICE_DOES_NOT_EXIST or ERROR_SERVICE_MARKED_FOR_DELETE)
                    throw new ScmException($"Service {name} does not exist.", err);
                throw Error($"OpenService({name})", err);
            }
            try
            {
                ApplyHardening(svc, name, delayedAutoStart, failureActions);
            }
            finally
            {
                CloseServiceHandle(svc);
            }
        }
        finally
        {
            CloseServiceHandle(scm);
        }
    }

    private static uint ClampToUInt(long value) =>
        value <= 0 ? 0 : value >= uint.MaxValue ? uint.MaxValue : (uint)value;

    private static void ApplyHardening(IntPtr svc, string name, bool delayedAutoStart, ServiceFailurePolicy? failureActions)
    {
        if (delayedAutoStart)
        {
            var delayed = new SERVICE_DELAYED_AUTO_START_INFO { fDelayedAutostart = true };
            if (!ChangeServiceConfig2Delayed(svc, SERVICE_CONFIG_DELAYED_AUTO_START_INFO, ref delayed))
                throw Error($"ChangeServiceConfig2(DelayedAutoStart, {name})", Marshal.GetLastWin32Error());
        }
        if (failureActions == null) return;

        int count = failureActions.Actions.Count;
        int actionSize = Marshal.SizeOf<SC_ACTION>();
        IntPtr buffer = count == 0 ? IntPtr.Zero : Marshal.AllocHGlobal(actionSize * count);
        try
        {
            for (int i = 0; i < count; i++)
            {
                ServiceFailureAction action = failureActions.Actions[i];
                uint delayMs = ClampToUInt((long)action.Delay.TotalMilliseconds);
                var native = new SC_ACTION { Type = action.Type, Delay = delayMs };
                Marshal.StructureToPtr(native, IntPtr.Add(buffer, i * actionSize), false);
            }
            var info = new SERVICE_FAILURE_ACTIONS
            {
                dwResetPeriod = ClampToUInt((long)failureActions.ResetPeriod.TotalSeconds),
                lpRebootMsg = IntPtr.Zero,
                lpCommand = IntPtr.Zero,
                cActions = (uint)count,
                lpsaActions = buffer,
            };
            if (!ChangeServiceConfig2Failure(svc, SERVICE_CONFIG_FAILURE_ACTIONS, ref info))
                throw Error($"ChangeServiceConfig2(FailureActions, {name})", Marshal.GetLastWin32Error());
            var flag = new SERVICE_FAILURE_ACTIONS_FLAG { fFailureActionsOnNonCrashFailures = true };
            if (!ChangeServiceConfig2FailureFlag(svc, SERVICE_CONFIG_FAILURE_ACTIONS_FLAG, ref flag))
                throw Error($"ChangeServiceConfig2(FailureActionsFlag, {name})", Marshal.GetLastWin32Error());
        }
        finally
        {
            if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
        }
    }

    public void Delete(string name)
    {
        IntPtr scm = OpenScm();
        try
        {
            IntPtr svc = OpenServiceW(scm, name, SERVICE_DELETE);
            if (svc == IntPtr.Zero)
            {
                int err = Marshal.GetLastWin32Error();
                if (err is ERROR_SERVICE_DOES_NOT_EXIST or ERROR_SERVICE_MARKED_FOR_DELETE) return;
                throw Error($"OpenService({name})", err);
            }
            try
            {
                if (!DeleteService(svc))
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err is not (ERROR_SERVICE_MARKED_FOR_DELETE or ERROR_SERVICE_DOES_NOT_EXIST))
                        throw Error($"DeleteService({name})", err);
                }
            }
            finally
            {
                CloseServiceHandle(svc);
            }
        }
        finally
        {
            CloseServiceHandle(scm);
        }
    }

    public void Start(string name, TimeSpan timeout)
    {
        IntPtr scm = OpenScm();
        try
        {
            IntPtr svc = OpenServiceW(scm, name, SERVICE_START | SERVICE_QUERY_STATUS);
            if (svc == IntPtr.Zero) throw Error($"OpenService({name})", Marshal.GetLastWin32Error());
            try
            {
                var deadline = DateTime.UtcNow + timeout;
                var status = QueryStatusProcess(svc);
                if (status.CurrentState == ServiceStates.Running) return;
                if (status.CurrentState != ServiceStates.StartPending)
                {
                    if (!StartServiceW(svc, 0, IntPtr.Zero))
                    {
                        int err = Marshal.GetLastWin32Error();
                        if (err != ERROR_SERVICE_ALREADY_RUNNING)
                            throw Error($"StartService({name})", err);
                    }
                }
                while (true)
                {
                    status = QueryStatusProcess(svc);
                    if (status.CurrentState == ServiceStates.Running) return;
                    if (status.CurrentState == ServiceStates.Stopped)
                        throw new ScmException(ExitMessage(name, status));
                    if (DateTime.UtcNow >= deadline)
                        throw new ScmException($"Service {name} did not reach the running state within {timeout.TotalSeconds:0} seconds.");
                    Thread.Sleep(100);
                }
            }
            finally
            {
                CloseServiceHandle(svc);
            }
        }
        finally
        {
            CloseServiceHandle(scm);
        }
    }

    public void Stop(string name, TimeSpan timeout)
    {
        IntPtr scm = OpenScm();
        try
        {
            IntPtr svc = OpenServiceW(scm, name, SERVICE_STOP | SERVICE_QUERY_STATUS);
            if (svc == IntPtr.Zero) throw Error($"OpenService({name})", Marshal.GetLastWin32Error());
            try
            {
                var deadline = DateTime.UtcNow + timeout;
                while (true)
                {
                    var status = QueryStatusProcess(svc);
                    if (status.CurrentState == ServiceStates.Stopped) return;
                    if (status.CurrentState != ServiceStates.StopPending)
                    {
                        if (!ControlService(svc, SERVICE_CONTROL_STOP, out var ignored))
                        {
                            int err = Marshal.GetLastWin32Error();
                            if (err is not (ERROR_SERVICE_NOT_ACTIVE or ERROR_SERVICE_CANNOT_ACCEPT_CTRL or ERROR_SERVICE_DOES_NOT_EXIST))
                                throw Error($"ControlService(Stop, {name})", err);
                        }
                    }
                    if (DateTime.UtcNow >= deadline)
                        throw new ScmException($"Service {name} did not stop within {timeout.TotalSeconds:0} seconds.");
                    Thread.Sleep(100);
                }
            }
            finally
            {
                CloseServiceHandle(svc);
            }
        }
        finally
        {
            CloseServiceHandle(scm);
        }
    }

    private static string ExitMessage(string name, SERVICE_STATUS_PROCESS status)
    {
        if (status.Win32ExitCode == 1066)
            return $"Service {name} stopped with service-specific error {status.ServiceSpecificExitCode}.";
        return $"Service {name} stopped with Win32 error {status.Win32ExitCode}.";
    }

    private static ScmException Error(string operation, int error) =>
        new($"{operation} failed: {new Win32Exception(error).Message}", error);

    private IntPtr OpenScm()
    {
        IntPtr scm = OpenSCManagerW(null, null, _managerAccess);
        if (scm == IntPtr.Zero)
        {
            int err = Marshal.GetLastWin32Error();
            throw Error("OpenSCManager", err);
        }
        return scm;
    }

    private static SERVICE_STATUS_PROCESS QueryStatusProcess(IntPtr svc)
    {
        if (!QueryServiceStatusEx(svc, SC_STATUS_PROCESS_INFO, out var status, Marshal.SizeOf<SERVICE_STATUS_PROCESS>(), out _))
            throw Error("QueryServiceStatusEx", Marshal.GetLastWin32Error());
        return status;
    }

    private static string QueryImagePath(IntPtr svc)
    {
        QueryServiceConfigW(svc, IntPtr.Zero, 0, out int needed);
        if (needed <= 0) return "";
        IntPtr buffer = Marshal.AllocHGlobal(needed);
        try
        {
            if (!QueryServiceConfigW(svc, buffer, needed, out _))
            {
                int err = Marshal.GetLastWin32Error();
                if (err != ERROR_INSUFFICIENT_BUFFER) throw Error("QueryServiceConfig", err);
                return "";
            }
            var config = Marshal.PtrToStructure<QUERY_SERVICE_CONFIGW>(buffer);
            return Marshal.PtrToStringUni(config.lpBinaryPathName) ?? "";
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SERVICE_STATUS
    {
        public uint ServiceType;
        public uint CurrentState;
        public uint ControlsAccepted;
        public uint Win32ExitCode;
        public uint ServiceSpecificExitCode;
        public uint CheckPoint;
        public uint WaitHint;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SERVICE_STATUS_PROCESS
    {
        public uint ServiceType;
        public uint CurrentState;
        public uint ControlsAccepted;
        public uint Win32ExitCode;
        public uint ServiceSpecificExitCode;
        public uint CheckPoint;
        public uint WaitHint;
        public uint ProcessId;
        public uint ServiceFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct QUERY_SERVICE_CONFIGW
    {
        public uint dwServiceType;
        public uint dwStartType;
        public uint dwErrorControl;
        public IntPtr lpBinaryPathName;
        public IntPtr lpLoadOrderGroup;
        public uint dwTagId;
        public IntPtr lpDependencies;
        public IntPtr lpServiceStartName;
        public IntPtr lpDisplayName;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SERVICE_SID_INFO
    {
        public uint serviceSidType;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SERVICE_DESCRIPTION
    {
        public IntPtr lpDescription;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SERVICE_DELAYED_AUTO_START_INFO
    {
        [MarshalAs(UnmanagedType.Bool)]
        public bool fDelayedAutostart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SERVICE_FAILURE_ACTIONS_FLAG
    {
        [MarshalAs(UnmanagedType.Bool)]
        public bool fFailureActionsOnNonCrashFailures;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SERVICE_FAILURE_ACTIONS
    {
        public uint dwResetPeriod;
        public IntPtr lpRebootMsg;
        public IntPtr lpCommand;
        public uint cActions;
        public IntPtr lpsaActions;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SC_ACTION
    {
        public uint Type;
        public uint Delay;
    }

    [DllImport("advapi32.dll", EntryPoint = "OpenSCManagerW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenSCManagerW(string? machineName, string? databaseName, uint access);

    [DllImport("advapi32.dll", EntryPoint = "OpenServiceW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenServiceW(IntPtr scm, string serviceName, uint access);

    [DllImport("advapi32.dll", EntryPoint = "CreateServiceW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateServiceW(
        IntPtr scm, string serviceName, string displayName, uint desiredAccess,
        uint serviceType, uint startType, uint errorControl, string binaryPathName,
        string? loadOrderGroup, IntPtr tagId, string? dependencies,
        string? serviceStartName, string? password);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteService(IntPtr service);

    [DllImport("advapi32.dll", EntryPoint = "ChangeServiceConfig2W", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ChangeServiceConfig2Sid(IntPtr service, uint infoLevel, ref SERVICE_SID_INFO info);

    [DllImport("advapi32.dll", EntryPoint = "ChangeServiceConfig2W", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ChangeServiceConfig2Desc(IntPtr service, uint infoLevel, ref SERVICE_DESCRIPTION info);

    [DllImport("advapi32.dll", EntryPoint = "ChangeServiceConfig2W", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ChangeServiceConfig2Delayed(IntPtr service, uint infoLevel, ref SERVICE_DELAYED_AUTO_START_INFO info);

    [DllImport("advapi32.dll", EntryPoint = "ChangeServiceConfig2W", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ChangeServiceConfig2Failure(IntPtr service, uint infoLevel, ref SERVICE_FAILURE_ACTIONS info);

    [DllImport("advapi32.dll", EntryPoint = "ChangeServiceConfig2W", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ChangeServiceConfig2FailureFlag(IntPtr service, uint infoLevel, ref SERVICE_FAILURE_ACTIONS_FLAG info);

    [DllImport("advapi32.dll", EntryPoint = "StartServiceW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool StartServiceW(IntPtr service, int argCount, IntPtr args);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ControlService(IntPtr service, uint control, out SERVICE_STATUS status);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceStatusEx(IntPtr service, int infoLevel, out SERVICE_STATUS_PROCESS status, int bufSize, out int bytesNeeded);

    [DllImport("advapi32.dll", EntryPoint = "QueryServiceConfigW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceConfigW(IntPtr service, IntPtr config, int bufSize, out int bytesNeeded);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseServiceHandle(IntPtr handle);
}
