using System.Runtime.InteropServices;
using BkCad.Update;

namespace BkCad.UpdateHost;

internal static class UpdateServiceHost
{
    private const uint SERVICE_WIN32_OWN_PROCESS = 0x10;
    private const uint SERVICE_ACCEPT_STOP = 0x1;
    private const uint SERVICE_ACCEPT_SHUTDOWN = 0x4;
    private const uint SERVICE_CONTROL_STOP = 0x1;
    private const uint SERVICE_CONTROL_SHUTDOWN = 0x5;
    private const uint SERVICE_STOPPED = 1;
    private const uint SERVICE_START_PENDING = 2;
    private const uint SERVICE_STOP_PENDING = 3;
    private const uint SERVICE_RUNNING = 4;

    private static readonly ServiceMainProc ServiceMainCallback = ServiceMain;
    private static readonly HandlerExProc HandlerExCallback = HandlerEx;

    private static IntPtr _statusHandle;
    private static CancellationTokenSource? _stop;
    private static readonly object StatusGate = new();

    public static int RunAsService()
    {
        var table = new SERVICE_TABLE_ENTRYW[]
        {
            new() { lpServiceName = UpdateServiceDefaults.ServiceName, lpServiceProc = ServiceMainCallback },
            new() { lpServiceName = null, lpServiceProc = null },
        };
        if (!StartServiceCtrlDispatcherW(table))
            return Marshal.GetLastWin32Error();
        return 0;
    }

    private static void ServiceMain(int argc, IntPtr argv)
    {
        _statusHandle = RegisterServiceCtrlHandlerExW(UpdateServiceDefaults.ServiceName, HandlerExCallback, IntPtr.Zero);
        if (_statusHandle == IntPtr.Zero) return;
        ReportStatus(SERVICE_START_PENDING, 0, 3000);

        var paths = UpdateHostPaths.Default();
        var startupMessages = new List<string>();
        ServiceInstaller.TryEnsureSecureDirectory(paths, startupMessages.Add);
        ServiceInstaller.TryEnsureLogsDirectory(paths, startupMessages.Add);
        HostLog log;
        try
        {
            log = HostLog.ForDailyFile(paths.LogsDir, "update");
        }
        catch (Exception)
        {
            log = HostLog.ConsoleOnly;
        }
        foreach (var message in startupMessages) log.Write(message);

        var cts = new CancellationTokenSource();
        _stop = cts;
        try
        {
            Directory.CreateDirectory(paths.CacheDir);
            using var http = UpdateFeed.CreateClient(UpdateEngineVersion.Current);
            using var downloadHttp = UpdateFeed.CreateDownloadClient(UpdateEngineVersion.Current);
            var engine = new UpdateEngine(http, downloadHttp, paths.CacheDir, paths.LogsDir,
                (message, error) => log.Write(error == null ? message : message + ": " + error.Message));
            var server = new UpdateHostServer(paths, engine, log.Write);
            log.Write("update service starting");
            ReportStatus(SERVICE_RUNNING, SERVICE_ACCEPT_STOP | SERVICE_ACCEPT_SHUTDOWN, 0);
            server.RunAsync(cts.Token).GetAwaiter().GetResult();
            log.Write("update service stopped");
            ReportStatus(SERVICE_STOPPED, 0, 0);
        }
        catch (Exception ex)
        {
            log.Write("update service failed: " + ex);
            ReportStatus(SERVICE_STOPPED, 0, 0, 1066, 1);
        }
        finally
        {
            _stop = null;
        }
    }

    private static uint HandlerEx(uint control, uint eventType, IntPtr eventData, IntPtr context)
    {
        if (control is SERVICE_CONTROL_STOP or SERVICE_CONTROL_SHUTDOWN)
        {
            ReportStatus(SERVICE_STOP_PENDING, 0, 5000);
            try { _stop?.Cancel(); } catch (ObjectDisposedException) { }
            return 0;
        }
        return 0;
    }

    private static void ReportStatus(uint state, uint controlsAccepted, uint waitHint,
        uint win32ExitCode = 0, uint serviceSpecificExitCode = 0)
    {
        lock (StatusGate)
        {
            if (_statusHandle == IntPtr.Zero) return;
            var status = new SERVICE_STATUS
            {
                ServiceType = SERVICE_WIN32_OWN_PROCESS,
                CurrentState = state,
                ControlsAccepted = controlsAccepted,
                Win32ExitCode = win32ExitCode,
                ServiceSpecificExitCode = serviceSpecificExitCode,
                CheckPoint = 0,
                WaitHint = waitHint,
            };
            SetServiceStatus(_statusHandle, ref status);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SERVICE_TABLE_ENTRYW
    {
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? lpServiceName;
        [MarshalAs(UnmanagedType.FunctionPtr)]
        public ServiceMainProc? lpServiceProc;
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

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void ServiceMainProc(int argc, IntPtr argv);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate uint HandlerExProc(uint control, uint eventType, IntPtr eventData, IntPtr context);

    [DllImport("advapi32.dll", EntryPoint = "StartServiceCtrlDispatcherW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool StartServiceCtrlDispatcherW([In] SERVICE_TABLE_ENTRYW[] table);

    [DllImport("advapi32.dll", EntryPoint = "RegisterServiceCtrlHandlerExW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr RegisterServiceCtrlHandlerExW(string serviceName, HandlerExProc handler, IntPtr context);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetServiceStatus(IntPtr statusHandle, ref SERVICE_STATUS status);
}
