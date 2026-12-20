using System.Runtime.InteropServices;

namespace BkCad.TunnelHost;

internal sealed record TunnelStats(long RxBytes, long TxBytes, long LastHandshakeUnix);

// Reads live peer counters from the WireGuard NT adapter created for a tunnel.
// The adapter is named after the configuration file (tunnel name), matching
// what WireGuardTunnelEngine passes to WireGuardCreateAdapter.
internal static class WireGuardStats
{
    private const int InterfaceSize = 80;
    private const int PeerSize = 136;
    private const int AllowedIpSize = 24;
    private const uint ErrorMoreData = 234;

    public static TunnelStats? TryRead(string tunnelName)
    {
        IntPtr adapter = IntPtr.Zero;
        try
        {
            adapter = WireGuardOpenAdapter(tunnelName);
            if (adapter == IntPtr.Zero) return null;
            uint size = 1024;
            IntPtr buffer = IntPtr.Zero;
            try
            {
                for (int attempt = 0; attempt < 8; attempt++)
                {
                    if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
                    buffer = Marshal.AllocHGlobal((int)size);
                    uint capacity = size;
                    if (WireGuardGetConfiguration(adapter, buffer, ref capacity))
                        return Parse(buffer, (int)capacity);
                    int err = Marshal.GetLastWin32Error();
                    if (err != ErrorMoreData) return null;
                    size = Math.Max(capacity, size * 2);
                    if (size > 4 * 1024 * 1024) return null;
                }
                return null;
            }
            finally
            {
                if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
            }
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            if (adapter != IntPtr.Zero)
            {
                try { WireGuardCloseAdapter(adapter); } catch (Exception) { }
            }
        }
    }

    internal static TunnelStats Parse(IntPtr buffer, int size)
    {
        if (size < InterfaceSize) return new TunnelStats(0, 0, 0);
        uint peers = (uint)Marshal.ReadInt32(buffer, 72);
        long rx = 0, tx = 0, lastHandshake = 0;
        int offset = InterfaceSize;
        for (uint i = 0; i < peers && offset + PeerSize <= size; i++)
        {
            tx += Marshal.ReadInt64(buffer, offset + 104);
            rx += Marshal.ReadInt64(buffer, offset + 112);
            long handshake = Marshal.ReadInt64(buffer, offset + 120);
            if (handshake > lastHandshake) lastHandshake = handshake;
            uint allowed = (uint)Marshal.ReadInt32(buffer, offset + 128);
            long next = (long)offset + PeerSize + (long)allowed * AllowedIpSize;
            if (next > size) break;
            offset = (int)next;
        }
        long unix = lastHandshake > 0 ? (lastHandshake / 10_000_000L) - 11_644_473_600L : 0;
        return new TunnelStats(rx, tx, unix);
    }

    [DllImport("wireguard.dll", EntryPoint = "WireGuardOpenAdapter", CallingConvention = CallingConvention.StdCall, SetLastError = true)]
    private static extern IntPtr WireGuardOpenAdapter([MarshalAs(UnmanagedType.LPWStr)] string name);

    [DllImport("wireguard.dll", EntryPoint = "WireGuardCloseAdapter", CallingConvention = CallingConvention.StdCall)]
    private static extern void WireGuardCloseAdapter(IntPtr adapter);

    [DllImport("wireguard.dll", EntryPoint = "WireGuardGetConfiguration", CallingConvention = CallingConvention.StdCall, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WireGuardGetConfiguration(IntPtr adapter, IntPtr bytes, ref uint byteCount);
}
