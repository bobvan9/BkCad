using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using BkCad.Tunnel;

namespace BkCad.TunnelHost;

internal static class TunnelServiceEntry
{
    private const uint SERVICE_WIN32_OWN_PROCESS = 0x10;
    private const uint SERVICE_ACCEPT_STOP = 0x1;
    private const uint SERVICE_ACCEPT_SHUTDOWN = 0x4;
    private const uint SERVICE_CONTROL_STOP = 0x1;
    private const uint SERVICE_CONTROL_INTERROGATE = 0x4;
    private const uint SERVICE_CONTROL_SHUTDOWN = 0x5;
    private const uint SERVICE_STOPPED = 1;
    private const uint SERVICE_START_PENDING = 2;
    private const uint SERVICE_STOP_PENDING = 3;
    private const uint SERVICE_RUNNING = 4;

    private static readonly ServiceMainProc ServiceMainCallback = ServiceMain;
    private static readonly HandlerExProc HandlerExCallback = HandlerEx;
    private static readonly object StatusGate = new();

    private static string _configPath = "";
    private static string _tunnelName = "";
    private static string _serviceName = "";
    private static HostLog _log = HostLog.ConsoleOnly;
    private static IntPtr _statusHandle;
    private static CancellationTokenSource? _stop;

    public static int Run(string configFile)
    {
        string fullPath = configFile;
        try { fullPath = Path.GetFullPath(configFile); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            Console.Error.WriteLine("invalid tunnel configuration path: " + ex.Message);
            return 2;
        }
        string name = Path.GetFileNameWithoutExtension(fullPath);
        if (!fullPath.EndsWith(".conf", StringComparison.OrdinalIgnoreCase) || !TunnelName.IsValid(name))
        {
            Console.Error.WriteLine("invalid tunnel configuration name: " + name);
            return 2;
        }
        var paths = TunnelPaths.Default();
        HostLog log;
        try
        {
            log = HostLog.ForDailyFile(paths.LogsDir, "tunnel-" + name);
        }
        catch (Exception)
        {
            log = HostLog.ConsoleOnly;
        }
        ServiceInstaller.TryEnsureLogsDirectory(paths, log.Write);
        _configPath = fullPath;
        _tunnelName = name;
        _serviceName = paths.ServiceName(name);
        _log = log;
        log.Write($"starting tunnel service {_serviceName} for {fullPath}");

        var table = new SERVICE_TABLE_ENTRYW[]
        {
            new() { lpServiceName = _serviceName, lpServiceProc = ServiceMainCallback },
            new() { lpServiceName = null, lpServiceProc = null },
        };
        if (!StartServiceCtrlDispatcherW(table))
        {
            int err = Marshal.GetLastWin32Error();
            log.Write("StartServiceCtrlDispatcher failed: " + new Win32Exception(err).Message);
            return err == 0 ? 1 : err;
        }
        return 0;
    }

    private static void ServiceMain(int argc, IntPtr argv)
    {
        _statusHandle = RegisterServiceCtrlHandlerExW(_serviceName, HandlerExCallback, IntPtr.Zero);
        if (_statusHandle == IntPtr.Zero)
        {
            _log.Write("could not register service control handler: " + new Win32Exception(Marshal.GetLastWin32Error()).Message);
            return;
        }
        ReportStatus(SERVICE_START_PENDING, 0, 30000);

        HostLog log = _log;
        var cts = new CancellationTokenSource();
        _stop = cts;
        WireGuardTunnelEngine? engine = null;
        try
        {
            string text = File.ReadAllText(_configPath, Encoding.UTF8);
            if (!TunnelConfigPolicy.IsAcceptable(text, out string reason))
                throw new WireGuardConfigException("configuration rejected (" + reason + ")");
            WireGuardTunnelConfig config = WireGuardTunnelConfig.Parse(_tunnelName, text);
            engine = new WireGuardTunnelEngine(log.Write);
            engine.Start(config, cts.Token);
            if (cts.IsCancellationRequested)
            {
                engine.Dispose();
                log.Write("tunnel service stopped during startup");
                ReportStatus(SERVICE_STOPPED, 0, 0);
                return;
            }
            ReportStatus(SERVICE_RUNNING, SERVICE_ACCEPT_STOP | SERVICE_ACCEPT_SHUTDOWN, 0);
            log.Write("tunnel service running");
            cts.Token.WaitHandle.WaitOne();
            log.Write("tunnel service stop requested");
            ReportStatus(SERVICE_STOP_PENDING, 0, 15000);
            engine.Dispose();
            engine = null;
            log.Write("tunnel service stopped");
            ReportStatus(SERVICE_STOPPED, 0, 0);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            engine?.Dispose();
            log.Write("tunnel service stopped during startup");
            ReportStatus(SERVICE_STOPPED, 0, 0);
        }
        catch (Exception ex)
        {
            log.Write("tunnel service failed: " + ex);
            try { engine?.Dispose(); } catch (Exception cleanupError) { log.Write("cleanup failed: " + cleanupError.Message); }
            ReportStatus(SERVICE_STOPPED, 0, 0, 1066, 1);
        }
        finally
        {
            _stop = null;
            cts.Dispose();
        }
    }

    private static uint HandlerEx(uint control, uint eventType, IntPtr eventData, IntPtr context)
    {
        if (control == SERVICE_CONTROL_STOP || control == SERVICE_CONTROL_SHUTDOWN)
        {
            ReportStatus(SERVICE_STOP_PENDING, 0, 15000);
            try { _stop?.Cancel(); } catch (ObjectDisposedException) { }
            return 0;
        }
        if (control == SERVICE_CONTROL_INTERROGATE)
            return 0;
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
