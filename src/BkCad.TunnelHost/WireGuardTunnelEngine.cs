using System.ComponentModel;

namespace BkCad.TunnelHost;

internal sealed class WireGuardTunnelEngine : IDisposable
{
    private readonly Action<string> _log;
    private IntPtr _adapter;
    private ulong _luid;
    private bool _networkTouched;
    private bool _closed;

    public WireGuardTunnelEngine(Action<string> log)
    {
        _log = log;
    }

    public string Name { get; private set; } = "";

    public void Start(WireGuardTunnelConfig config, CancellationToken stopToken)
    {
        if (_adapter != IntPtr.Zero)
            throw new InvalidOperationException("engine already started");
        Name = config.Name;
        stopToken.ThrowIfCancellationRequested();
        config.ResolveEndpoints();
        Guid guid = WireGuardNative.DeterministicGuid(config.Name);
        _adapter = CreateAdapterWithBootRetry(config.Name, guid, stopToken);
        try
        {
            _luid = WireGuardNative.GetAdapterLuid(_adapter);
            if (_luid == 0)
                throw new InvalidOperationException("adapter LUID is zero");
            uint? driverVersion = WireGuardNative.TryGetRunningDriverVersion();
            if (driverVersion is uint version)
                _log($"using WireGuardNT {version >> 16}.{version & 0xFFFF}");
            if (!WireGuardNative.TryEnableLogging(_adapter, out int logError))
                _log($"could not enable adapter logging: {new Win32Exception(logError).Message}");

            byte[] driverConfig = config.BuildDriverConfiguration();
            WireGuardNative.SetConfiguration(_adapter, driverConfig);
            stopToken.ThrowIfCancellationRequested();
            WireGuardNative.SetAdapterState(_adapter, WireGuardNative.AdapterStateUp);
            stopToken.ThrowIfCancellationRequested();
            _networkTouched = true;
            WireGuardNetwork.Configure(_luid, config, _log);
            _log($"tunnel '{config.Name}' is up");
        }
        catch
        {
            Cleanup();
            throw;
        }
    }

    public void Dispose()
    {
        Cleanup();
    }

    private IntPtr CreateAdapterWithBootRetry(string name, Guid guid, CancellationToken stopToken)
    {
        bool startedAtBoot = Environment.TickCount64 < 120_000;
        int attempts = startedAtBoot ? 15 : 1;
        Exception? last = null;
        for (int i = 0; i < attempts; i++)
        {
            if (i > 0)
            {
                _log("retrying adapter creation after boot: " + last?.Message);
                if (stopToken.WaitHandle.WaitOne(TimeSpan.FromSeconds(1)))
                    stopToken.ThrowIfCancellationRequested();
            }
            try
            {
                return WireGuardNative.CreateAdapter(name, guid);
            }
            catch (Win32Exception ex)
            {
                last = ex;
            }
        }
        throw last ?? new InvalidOperationException("adapter creation failed");
    }

    private void Cleanup()
    {
        if (_closed)
            return;
        _closed = true;
        try
        {
            if (_adapter != IntPtr.Zero && _networkTouched)
            {
                WireGuardNetwork.Flush(_luid, _log);
                _networkTouched = false;
            }
            else if (_adapter != IntPtr.Zero && _luid != 0)
            {
                WireGuardNative.SetAdapterState(_adapter, WireGuardNative.AdapterStateDown);
            }
        }
        catch (Exception ex)
        {
            _log("tunnel cleanup failed: " + ex.Message);
        }
        finally
        {
            if (_adapter != IntPtr.Zero)
            {
                WireGuardNative.CloseAdapter(_adapter);
                _adapter = IntPtr.Zero;
            }
            _luid = 0;
        }
    }
}
