using System.Runtime.InteropServices;
using System.Text;

namespace BkCad.TunnelHost;

internal static class TunnelServiceEntry
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private delegate bool TunnelServiceProc([MarshalAs(UnmanagedType.LPWStr)] string confFile);

    public static int Run(string configFile)
    {
        string fullPath = configFile;
        try { fullPath = Path.GetFullPath(configFile); } catch (Exception) { }
        HostLog log;
        try
        {
            var paths = TunnelPaths.Default();
            string name = Path.GetFileNameWithoutExtension(fullPath);
            log = HostLog.ForFile(Path.Combine(paths.LogsDir, "tunnel-" + name + ".log"));
        }
        catch (Exception)
        {
            log = HostLog.ConsoleOnly;
        }
        log.Write("starting tunnel service for " + fullPath);
        string dllPath = Path.Combine(AppContext.BaseDirectory, "tunnel.dll");
        if (!NativeLibrary.TryLoad(dllPath, out IntPtr module))
        {
            log.Write("could not load " + dllPath);
            return 1;
        }
        if (!NativeLibrary.TryGetExport(module, "WireGuardTunnelService", out IntPtr proc))
        {
            log.Write("tunnel.dll does not export WireGuardTunnelService");
            return 1;
        }
        try
        {
            var entry = Marshal.GetDelegateForFunctionPointer<TunnelServiceProc>(proc);
            bool ok = entry(fullPath);
            log.Write("tunnel service exited: " + (ok ? "ok" : "error"));
            return ok ? 0 : 1;
        }
        catch (Exception ex)
        {
            log.Write("tunnel service failed: " + ex);
            return 1;
        }
    }
}
