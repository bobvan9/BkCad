using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace BkCad.TunnelHost;

internal static class WireGuardNative
{
    public const uint AdapterStateDown = 0;
    public const uint AdapterStateUp = 1;
    public const uint AdapterLogOff = 0;
    public const uint AdapterLogOn = 1;

    private const int ErrorNotFound = 1168;

    public static Guid DeterministicGuid(string tunnelName)
    {
        byte[] input = Encoding.UTF8.GetBytes("BkCad WireGuard Windows GUID v1\0" + tunnelName);
        byte[] hash = SHA256.HashData(input);
        return new Guid(hash.AsSpan(0, 16));
    }

    public static IntPtr CreateAdapter(string tunnelName, Guid guid)
    {
        IntPtr adapter = WireGuardCreateAdapter(tunnelName, "WireGuard", ref guid);
        if (adapter == IntPtr.Zero)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "WireGuardCreateAdapter failed");
        return adapter;
    }

    public static void CloseAdapter(IntPtr adapter)
    {
        if (adapter != IntPtr.Zero)
            WireGuardCloseAdapter(adapter);
    }

    public static ulong GetAdapterLuid(IntPtr adapter)
    {
        WireGuardGetAdapterLUID(adapter, out ulong luid);
        return luid;
    }

    public static void SetConfiguration(IntPtr adapter, byte[] configuration)
    {
        if (!WireGuardSetConfiguration(adapter, configuration, (uint)configuration.Length))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "WireGuardSetConfiguration failed");
    }

    public static void SetAdapterState(IntPtr adapter, uint state)
    {
        if (!WireGuardSetAdapterState(adapter, state))
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"WireGuardSetAdapterState({state}) failed");
    }

    public static bool TryEnableLogging(IntPtr adapter, out int error)
    {
        if (WireGuardSetAdapterLogging(adapter, AdapterLogOn))
        {
            error = 0;
            return true;
        }
        error = Marshal.GetLastWin32Error();
        return false;
    }

    public static uint? TryGetRunningDriverVersion()
    {
        uint version = WireGuardGetRunningDriverVersion();
        return version == 0 ? null : version;
    }

    public static bool IsNotFound(int error) => error == ErrorNotFound;

    [DllImport("wireguard.dll", EntryPoint = "WireGuardCreateAdapter", CallingConvention = CallingConvention.StdCall,
        CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern IntPtr WireGuardCreateAdapter(string name, string tunnelType, ref Guid requestedGuid);

    [DllImport("wireguard.dll", EntryPoint = "WireGuardCloseAdapter", CallingConvention = CallingConvention.StdCall,
        ExactSpelling = true)]
    private static extern void WireGuardCloseAdapter(IntPtr adapter);

    [DllImport("wireguard.dll", EntryPoint = "WireGuardGetAdapterLUID", CallingConvention = CallingConvention.StdCall,
        ExactSpelling = true)]
    private static extern void WireGuardGetAdapterLUID(IntPtr adapter, out ulong luid);

    [DllImport("wireguard.dll", EntryPoint = "WireGuardSetConfiguration", CallingConvention = CallingConvention.StdCall,
        SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WireGuardSetConfiguration(IntPtr adapter, byte[] config, uint bytes);

    [DllImport("wireguard.dll", EntryPoint = "WireGuardSetAdapterState", CallingConvention = CallingConvention.StdCall,
        SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WireGuardSetAdapterState(IntPtr adapter, uint state);

    [DllImport("wireguard.dll", EntryPoint = "WireGuardSetAdapterLogging", CallingConvention = CallingConvention.StdCall,
        SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WireGuardSetAdapterLogging(IntPtr adapter, uint logState);

    [DllImport("wireguard.dll", EntryPoint = "WireGuardGetRunningDriverVersion", CallingConvention = CallingConvention.StdCall,
        SetLastError = true, ExactSpelling = true)]
    private static extern uint WireGuardGetRunningDriverVersion();
}
