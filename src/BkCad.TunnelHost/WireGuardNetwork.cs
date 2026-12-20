using System.Buffers.Binary;
using System.ComponentModel;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace BkCad.TunnelHost;

// Applies addresses, routes, interface options and DNS to the WireGuard NT
// adapter through the Windows IP Helper API, mirroring what the stock
// WireGuard tunnel service does after bringing an adapter up.
internal static unsafe class WireGuardNetwork
{
    private const ushort AddressFamilyIPv4 = 2;
    private const ushort AddressFamilyIPv6 = 23;
    private const uint ErrorNotFound = 1168;
    private const uint ErrorObjectAlreadyExists = 5010;

    private const int TableDataOffset = 8;
    private const int DadStatePreferred = 4;
    private const int RouterDiscoveryDisabled = 0;
    private const int ProtocolNetMgmt = 3;

    private const uint DnsFlagIPv6 = 0x0001;
    private const uint DnsFlagNameserver = 0x0002;
    private const uint DnsFlagSearchList = 0x0004;

    [StructLayout(LayoutKind.Explicit, Size = 28)]
    internal struct SOCKADDR_INET
    {
        [FieldOffset(0)] public ushort Family;
        [FieldOffset(2)] public ushort Port;
        [FieldOffset(4)] public uint FlowInfoOrV4Address;
        [FieldOffset(8)] public uint V6Address0;
        [FieldOffset(12)] public uint V6Address1;
        [FieldOffset(16)] public uint V6Address2;
        [FieldOffset(20)] public uint V6Address3;
        [FieldOffset(24)] public uint ScopeId;

        public static SOCKADDR_INET FromAddress(IPAddress address, ushort port = 0)
        {
            var result = new SOCKADDR_INET
            {
                Port = BinaryPrimitives.ReverseEndianness(port),
            };
            byte[] bytes = address.GetAddressBytes();
            if (address.AddressFamily == AddressFamily.InterNetwork && bytes.Length == 4)
            {
                result.Family = AddressFamilyIPv4;
                result.FlowInfoOrV4Address = BinaryPrimitives.ReadUInt32LittleEndian(bytes);
            }
            else if (address.AddressFamily == AddressFamily.InterNetworkV6 && bytes.Length == 16)
            {
                result.Family = AddressFamilyIPv6;
                result.V6Address0 = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(0, 4));
                result.V6Address1 = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4, 4));
                result.V6Address2 = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(8, 4));
                result.V6Address3 = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(12, 4));
            }
            return result;
        }

        public IPAddress? ToAddress()
        {
            if (Family == AddressFamilyIPv4)
            {
                byte[] bytes = new byte[4];
                BinaryPrimitives.WriteUInt32LittleEndian(bytes, FlowInfoOrV4Address);
                return new IPAddress(bytes);
            }
            if (Family == AddressFamilyIPv6)
            {
                byte[] bytes = new byte[16];
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(0, 4), V6Address0);
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4, 4), V6Address1);
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8, 4), V6Address2);
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12, 4), V6Address3);
                return new IPAddress(bytes);
            }
            return null;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct IP_ADDRESS_PREFIX
    {
        public SOCKADDR_INET Prefix;
        public byte PrefixLength;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MIB_UNICASTIPADDRESS_ROW
    {
        public SOCKADDR_INET Address;
        public ulong InterfaceLuid;
        public uint InterfaceIndex;
        public int PrefixOrigin;
        public int SuffixOrigin;
        public uint ValidLifetime;
        public uint PreferredLifetime;
        public byte OnLinkPrefixLength;
        public byte SkipAsSource;
        public int DadState;
        public uint ScopeId;
        public long CreationTimeStamp;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MIB_IPFORWARD_ROW2
    {
        public ulong InterfaceLuid;
        public uint InterfaceIndex;
        public IP_ADDRESS_PREFIX DestinationPrefix;
        public SOCKADDR_INET NextHop;
        public byte SitePrefixLength;
        public uint ValidLifetime;
        public uint PreferredLifetime;
        public uint Metric;
        public int Protocol;
        public byte Loopback;
        public byte AutoconfigureAddress;
        public byte Publish;
        public byte Immortal;
        public uint Age;
        public int Origin;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MIB_IPINTERFACE_ROW
    {
        public ushort Family;
        public ulong InterfaceLuid;
        public uint InterfaceIndex;
        public uint MaxReassemblySize;
        public ulong InterfaceIdentifier;
        public uint MinRouterAdvertisementInterval;
        public uint MaxRouterAdvertisementInterval;
        public byte AdvertisingEnabled;
        public byte ForwardingEnabled;
        public byte WeakHostSend;
        public byte WeakHostReceive;
        public byte UseAutomaticMetric;
        public byte UseNeighborUnreachabilityDetection;
        public byte ManagedAddressConfigurationSupported;
        public byte OtherStatefulConfigurationSupported;
        public byte AdvertiseDefaultRoute;
        public int RouterDiscoveryBehavior;
        public uint DadTransmits;
        public uint BaseReachableTime;
        public uint RetransmitTime;
        public uint PathMtuDiscoveryTimeout;
        public int LinkLocalAddressBehavior;
        public uint LinkLocalAddressTimeout;
        public fixed uint ZoneIndices[16];
        public uint SitePrefixLength;
        public uint Metric;
        public uint NlMtu;
        public byte Connected;
        public byte SupportsWakeUpPatterns;
        public byte SupportsNeighborDiscovery;
        public byte SupportsRouterDiscovery;
        public uint ReachableTime;
        public byte TransmitOffload;
        public byte ReceiveOffload;
        public byte DisableDefaultRoutes;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DNS_INTERFACE_SETTINGS
    {
        public uint Version;
        public uint Reserved;
        public ulong Flags;
        public IntPtr Domain;
        public IntPtr NameServer;
        public IntPtr SearchList;
        public uint RegistrationEnabled;
        public uint RegisterAdapterName;
        public uint EnableLLMNR;
        public uint QueryAdapterName;
        public IntPtr ProfileNameServer;
    }

    public static void Configure(ulong luid, WireGuardTunnelConfig config, Action<string> log)
    {
        if (luid == 0)
            throw new ArgumentException("adapter LUID is zero", nameof(luid));
        IReadOnlyList<WireGuardIpPrefix> routes = config.Routes();
        bool hasV4 = config.Interface.Addresses.Any(a => a.IsIPv4)
            || routes.Any(r => r.IsIPv4)
            || config.Interface.Dns.Any(d => d.AddressFamily == AddressFamily.InterNetwork);
        bool hasV6 = config.Interface.Addresses.Any(a => !a.IsIPv4)
            || routes.Any(r => !r.IsIPv4)
            || config.Interface.Dns.Any(d => d.AddressFamily == AddressFamily.InterNetworkV6);
        if (hasV4)
            ConfigureFamilyWithRetry(luid, AddressFamilyIPv4, config, routes, log);
        if (hasV6)
            ConfigureFamilyWithRetry(luid, AddressFamilyIPv6, config, routes, log);
    }

    public static void Flush(ulong luid, Action<string>? log = null)
    {
        if (luid == 0)
            return;
        FlushFamily(luid, AddressFamilyIPv4, log);
        FlushFamily(luid, AddressFamilyIPv6, log);
    }

    private static void FlushFamily(ulong luid, ushort family, Action<string>? log)
    {
        uint err = FlushRoutes(luid, family);
        if (err != 0 && err != ErrorNotFound)
            log?.Invoke($"flush routes IPv{(family == AddressFamilyIPv4 ? 4 : 6)} returned {err}");
        err = FlushAddresses(luid, family);
        if (err != 0 && err != ErrorNotFound)
            log?.Invoke($"flush addresses IPv{(family == AddressFamilyIPv4 ? 4 : 6)} returned {err}");
        err = SetDns(luid, family, Array.Empty<IPAddress>());
        if (err != 0 && err != ErrorNotFound)
            log?.Invoke($"flush DNS IPv{(family == AddressFamilyIPv4 ? 4 : 6)} returned {err}");
    }

    private static void ConfigureFamilyWithRetry(
        ulong luid, ushort family, WireGuardTunnelConfig config,
        IReadOnlyList<WireGuardIpPrefix> routes, Action<string> log)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(15);
        bool loggedRetry = false;
        while (true)
        {
            uint err = ConfigureFamily(luid, family, config, routes);
            if (err == 0)
                return;
            if (err != ErrorNotFound || DateTime.UtcNow >= deadline)
                throw new Win32Exception((int)err,
                    $"failed to configure IPv{(family == AddressFamilyIPv4 ? 4 : 6)} interface: {new Win32Exception((int)err).Message}");
            if (!loggedRetry)
            {
                loggedRetry = true;
                log($"IPv{(family == AddressFamilyIPv4 ? 4 : 6)} interface not ready yet, retrying");
            }
            Thread.Sleep(250);
        }
    }

    private static uint ConfigureFamily(
        ulong luid, ushort family, WireGuardTunnelConfig config, IReadOnlyList<WireGuardIpPrefix> routes)
    {
        bool ipv4 = family == AddressFamilyIPv4;
        List<WireGuardIpPrefix> familyRoutes = routes.Where(r => r.IsIPv4 == ipv4).ToList();
        List<WireGuardIpPrefix> familyAddresses = config.Interface.Addresses.Where(a => a.IsIPv4 == ipv4).ToList();
        bool hasDefault = familyRoutes.Any(r => r.PrefixLength == 0);

        uint err = FlushRoutes(luid, family);
        if (err != 0)
            return err;
        foreach (WireGuardIpPrefix route in familyRoutes)
        {
            err = AddRoute(luid, route);
            if (err != 0)
                return err;
        }

        err = FlushAddresses(luid, family);
        if (err != 0)
            return err;
        foreach (WireGuardIpPrefix address in familyAddresses)
        {
            err = AddAddress(luid, address);
            if (err != 0)
                return err;
        }

        var row = new MIB_IPINTERFACE_ROW();
        InitializeIpInterfaceEntry(ref row);
        row.Family = family;
        row.InterfaceLuid = luid;
        err = GetIpInterfaceEntry(ref row);
        if (err != 0)
            return err;
        row.RouterDiscoveryBehavior = RouterDiscoveryDisabled;
        row.DadTransmits = 0;
        row.ManagedAddressConfigurationSupported = 0;
        row.OtherStatefulConfigurationSupported = 0;
        if (config.Interface.Mtu > 0 && (familyAddresses.Count > 0 || familyRoutes.Count > 0))
            row.NlMtu = (uint)config.Interface.Mtu;
        if (hasDefault)
        {
            row.UseAutomaticMetric = 0;
            row.Metric = 0;
        }
        err = SetIpInterfaceEntry(ref row);
        if (err != 0)
            return err;

        return SetDns(luid, family, config.Interface.Dns);
    }

    private static uint FlushRoutes(ulong luid, ushort family)
    {
        uint err = GetIpForwardTable2(family, out IntPtr table);
        if (err != 0)
            return err;
        try
        {
            uint count = *(uint*)table;
            var rows = (MIB_IPFORWARD_ROW2*)((byte*)table + TableDataOffset);
            for (uint i = 0; i < count; i++)
            {
                if (rows[i].InterfaceLuid == luid)
                    DeleteIpForwardEntry2(ref rows[i]);
            }
        }
        finally
        {
            FreeMibTable(table);
        }
        return 0;
    }

    private static uint FlushAddresses(ulong luid, ushort family)
    {
        uint err = GetUnicastIpAddressTable(family, out IntPtr table);
        if (err != 0)
            return err;
        try
        {
            uint count = *(uint*)table;
            var rows = (MIB_UNICASTIPADDRESS_ROW*)((byte*)table + TableDataOffset);
            for (uint i = 0; i < count; i++)
            {
                if (rows[i].InterfaceLuid == luid)
                    DeleteUnicastIpAddressEntry(ref rows[i]);
            }
        }
        finally
        {
            FreeMibTable(table);
        }
        return 0;
    }

    private static uint AddRoute(ulong luid, WireGuardIpPrefix route)
    {
        var row = new MIB_IPFORWARD_ROW2();
        InitializeIpForwardEntry(ref row);
        row.InterfaceLuid = luid;
        row.DestinationPrefix = new IP_ADDRESS_PREFIX
        {
            Prefix = SOCKADDR_INET.FromAddress(route.Address),
            PrefixLength = route.PrefixLength,
        };
        row.NextHop = SOCKADDR_INET.FromAddress(route.IsIPv4 ? IPAddress.Any : IPAddress.IPv6Any);
        row.Metric = 0;
        row.Protocol = ProtocolNetMgmt;
        uint err = CreateIpForwardEntry2(ref row);
        return err == ErrorObjectAlreadyExists ? 0 : err;
    }

    private static uint AddAddress(ulong luid, WireGuardIpPrefix address)
    {
        var row = new MIB_UNICASTIPADDRESS_ROW();
        InitializeUnicastIpAddressEntry(ref row);
        row.InterfaceLuid = luid;
        row.DadState = DadStatePreferred;
        row.ValidLifetime = uint.MaxValue;
        row.PreferredLifetime = uint.MaxValue;
        row.Address = SOCKADDR_INET.FromAddress(address.Address);
        row.OnLinkPrefixLength = address.PrefixLength;
        uint err = CreateUnicastIpAddressEntry(ref row);
        return err == ErrorObjectAlreadyExists ? 0 : err;
    }

    private static uint SetDns(ulong luid, ushort family, IReadOnlyList<IPAddress> servers)
    {
        uint err = ConvertInterfaceLuidToGuid(ref luid, out Guid guid);
        if (err != 0)
            return err;
        bool ipv4 = family == AddressFamilyIPv4;
        string joined = string.Join(",", servers
            .Where(s => (s.AddressFamily == AddressFamily.InterNetwork) == ipv4)
            .Select(s => s.ToString()));
        IntPtr nameServer = Marshal.StringToHGlobalUni(joined);
        IntPtr searchList = Marshal.StringToHGlobalUni("");
        try
        {
            var settings = new DNS_INTERFACE_SETTINGS
            {
                Version = 1,
                Flags = DnsFlagNameserver | DnsFlagSearchList | (ipv4 ? 0u : DnsFlagIPv6),
                NameServer = nameServer,
                SearchList = searchList,
            };
            return SetInterfaceDnsSettings(ref guid, ref settings);
        }
        finally
        {
            Marshal.FreeHGlobal(nameServer);
            Marshal.FreeHGlobal(searchList);
        }
    }

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern uint GetIpForwardTable2(ushort family, out IntPtr table);

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern uint GetUnicastIpAddressTable(ushort family, out IntPtr table);

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern void FreeMibTable(IntPtr table);

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern uint DeleteIpForwardEntry2(ref MIB_IPFORWARD_ROW2 row);

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern uint CreateIpForwardEntry2(ref MIB_IPFORWARD_ROW2 row);

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern void InitializeIpForwardEntry(ref MIB_IPFORWARD_ROW2 row);

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern uint DeleteUnicastIpAddressEntry(ref MIB_UNICASTIPADDRESS_ROW row);

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern uint CreateUnicastIpAddressEntry(ref MIB_UNICASTIPADDRESS_ROW row);

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern void InitializeUnicastIpAddressEntry(ref MIB_UNICASTIPADDRESS_ROW row);

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern uint GetIpInterfaceEntry(ref MIB_IPINTERFACE_ROW row);

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern uint SetIpInterfaceEntry(ref MIB_IPINTERFACE_ROW row);

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern void InitializeIpInterfaceEntry(ref MIB_IPINTERFACE_ROW row);

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern uint ConvertInterfaceLuidToGuid(ref ulong luid, out Guid guid);

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern uint SetInterfaceDnsSettings(ref Guid interfaceGuid, ref DNS_INTERFACE_SETTINGS settings);
}
