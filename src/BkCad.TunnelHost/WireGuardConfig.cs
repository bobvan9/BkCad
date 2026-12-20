using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace BkCad.TunnelHost;

internal sealed class WireGuardConfigException : Exception
{
    public WireGuardConfigException(string message) : base(message) { }
}

internal sealed record WireGuardIpPrefix(IPAddress Address, byte PrefixLength)
{
    public bool IsIPv4 => Address.AddressFamily == AddressFamily.InterNetwork;

    public int BitLength => IsIPv4 ? 32 : 128;

    public IPAddress MaskedAddress
    {
        get
        {
            byte[] bytes = Address.GetAddressBytes();
            int fullBytes = PrefixLength / 8;
            int remaining = PrefixLength % 8;
            for (int i = 0; i < bytes.Length; i++)
            {
                if (i < fullBytes) continue;
                if (i == fullBytes && remaining > 0)
                {
                    bytes[i] &= (byte)(0xFF << (8 - remaining));
                    continue;
                }
                bytes[i] = 0;
            }
            return new IPAddress(bytes);
        }
    }

    public override string ToString() => $"{Address}/{PrefixLength}";
}

internal sealed class WireGuardPeerConfig
{
    public byte[]? PublicKey;
    public byte[]? PresharedKey;
    public ushort PersistentKeepalive;
    public string? EndpointHost;
    public ushort EndpointPort;
    public IPAddress? EndpointAddress;
    public List<WireGuardIpPrefix> AllowedIps { get; } = new();
}

internal sealed class WireGuardInterfaceConfig
{
    public byte[]? PrivateKey;
    public ushort ListenPort;
    public int Mtu;
    public List<WireGuardIpPrefix> Addresses { get; } = new();
    public List<IPAddress> Dns { get; } = new();
}

internal sealed class WireGuardTunnelConfig
{
    private const int InterfaceSize = 80;
    private const int PeerSize = 136;
    private const int AllowedIpSize = 24;

    private const uint InterfaceHasPrivateKey = 1u << 1;
    private const uint InterfaceHasListenPort = 1u << 2;
    private const uint InterfaceReplacePeers = 1u << 3;

    private const uint PeerHasPublicKey = 1u << 0;
    private const uint PeerHasPresharedKey = 1u << 1;
    private const uint PeerHasPersistentKeepalive = 1u << 2;
    private const uint PeerHasEndpoint = 1u << 3;
    private const uint PeerReplaceAllowedIPs = 1u << 5;

    private const ushort AddressFamilyIPv4 = 2;
    private const ushort AddressFamilyIPv6 = 23;

    public string Name { get; }

    public WireGuardInterfaceConfig Interface { get; } = new();

    public List<WireGuardPeerConfig> Peers { get; } = new();

    private WireGuardTunnelConfig(string name)
    {
        Name = name;
    }

    public static WireGuardTunnelConfig Parse(string name, string text)
    {
        var config = new WireGuardTunnelConfig(name);
        bool interfaceSeen = false;
        bool inInterface = false;
        WireGuardPeerConfig? currentPeer = null;

        foreach (string rawLine in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line[0] == '#')
                continue;
            if (line[0] == '[')
            {
                if (line[^1] != ']')
                    throw new WireGuardConfigException("malformed section header");
                string section = line[1..^1].Trim();
                if (section.Equals("Interface", StringComparison.OrdinalIgnoreCase))
                {
                    if (interfaceSeen)
                        throw new WireGuardConfigException("duplicate [Interface] section");
                    interfaceSeen = true;
                    inInterface = true;
                    currentPeer = null;
                }
                else if (section.Equals("Peer", StringComparison.OrdinalIgnoreCase))
                {
                    inInterface = false;
                    currentPeer = new WireGuardPeerConfig();
                    config.Peers.Add(currentPeer);
                }
                else
                {
                    throw new WireGuardConfigException($"unknown section [{section}]");
                }
                continue;
            }
            int eq = line.IndexOf('=');
            if (eq <= 0)
                throw new WireGuardConfigException("malformed setting line");
            string key = line[..eq].Trim();
            string value = line[(eq + 1)..].Trim();
            if (key.Length == 0)
                throw new WireGuardConfigException("empty setting name");
            if (!inInterface && currentPeer == null)
                throw new WireGuardConfigException("setting outside a section");
            if (inInterface)
                config.ParseInterfaceSetting(key, value);
            else
                ParsePeerSetting(currentPeer!, key, value);
        }

        if (!interfaceSeen)
            throw new WireGuardConfigException("missing [Interface] section");
        if (config.Interface.PrivateKey == null)
            throw new WireGuardConfigException("missing Interface PrivateKey");
        foreach (WireGuardPeerConfig peer in config.Peers)
        {
            if (peer.PublicKey == null)
                throw new WireGuardConfigException("missing Peer PublicKey");
        }
        config.Deduplicate();
        return config;
    }

    public static WireGuardTunnelConfig LoadFile(string path, string name)
    {
        var info = new FileInfo(path);
        if (!info.Exists)
            throw new WireGuardConfigException("configuration file not found");
        if (info.Length > 64 * 1024)
            throw new WireGuardConfigException("configuration file is too large");
        return Parse(name, File.ReadAllText(path, System.Text.Encoding.UTF8));
    }

    public void ResolveEndpoints()
    {
        foreach (WireGuardPeerConfig peer in Peers)
        {
            if (string.IsNullOrEmpty(peer.EndpointHost))
                continue;
            if (IPAddress.TryParse(peer.EndpointHost, out IPAddress? literal) && literal != null && !IsScoped(literal))
            {
                peer.EndpointAddress = literal;
                continue;
            }
            IPAddress[] addresses;
            try
            {
                addresses = Dns.GetHostAddresses(peer.EndpointHost);
            }
            catch (Exception ex) when (ex is SocketException or ArgumentException)
            {
                throw new WireGuardConfigException($"could not resolve endpoint '{peer.EndpointHost}': {ex.Message}");
            }
            IPAddress? chosen = addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)
                ?? addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetworkV6);
            if (chosen == null)
                throw new WireGuardConfigException($"endpoint '{peer.EndpointHost}' did not resolve to an IP address");
            peer.EndpointAddress = chosen;
        }
    }

    public IReadOnlyList<WireGuardIpPrefix> Routes()
    {
        var routes = new List<WireGuardIpPrefix>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (WireGuardPeerConfig peer in Peers)
        {
            foreach (WireGuardIpPrefix allowed in peer.AllowedIps)
            {
                var route = new WireGuardIpPrefix(allowed.MaskedAddress, allowed.PrefixLength);
                if (seen.Add(route.ToString()))
                    routes.Add(route);
            }
        }
        return routes;
    }

    public byte[] BuildDriverConfiguration()
    {
        for (int i = 0; i < Peers.Count; i++)
        {
            WireGuardPeerConfig peer = Peers[i];
            if (peer.PublicKey == null)
                throw new WireGuardConfigException($"peer {i + 1} is missing a public key");
            if (!string.IsNullOrEmpty(peer.EndpointHost) && peer.EndpointAddress == null)
                throw new WireGuardConfigException("endpoints must be resolved before building the driver configuration");
        }
        if (Interface.PrivateKey == null || Interface.PrivateKey.Length != 32)
            throw new WireGuardConfigException("interface private key is missing");

        int size = InterfaceSize;
        foreach (WireGuardPeerConfig peer in Peers)
        {
            size = checked(size + PeerSize + peer.AllowedIps.Count * AllowedIpSize);
        }
        byte[] buffer = new byte[size];

        uint interfaceFlags = InterfaceHasPrivateKey | InterfaceReplacePeers;
        if (Interface.ListenPort > 0)
            interfaceFlags |= InterfaceHasListenPort;
        WriteUInt32(buffer, 0, interfaceFlags);
        WriteUInt16(buffer, 4, Interface.ListenPort);
        Array.Copy(Interface.PrivateKey, 0, buffer, 6, 32);
        WriteUInt32(buffer, 72, (uint)Peers.Count);

        int offset = InterfaceSize;
        foreach (WireGuardPeerConfig peer in Peers)
        {
            uint flags = PeerHasPublicKey | PeerReplaceAllowedIPs;
            if (peer.PresharedKey != null)
                flags |= PeerHasPresharedKey;
            if (peer.PersistentKeepalive > 0)
                flags |= PeerHasPersistentKeepalive;
            if (peer.EndpointAddress != null && peer.EndpointPort > 0)
                flags |= PeerHasEndpoint;
            WriteUInt32(buffer, offset, flags);
            Array.Copy(peer.PublicKey!, 0, buffer, offset + 8, 32);
            if (peer.PresharedKey != null)
                Array.Copy(peer.PresharedKey, 0, buffer, offset + 40, 32);
            WriteUInt16(buffer, offset + 72, peer.PersistentKeepalive);
            if (peer.EndpointAddress != null && peer.EndpointPort > 0)
                WriteEndPoint(buffer, offset + 76, peer.EndpointAddress, peer.EndpointPort);
            WriteUInt32(buffer, offset + 128, (uint)peer.AllowedIps.Count);
            offset += PeerSize;

            foreach (WireGuardIpPrefix allowed in peer.AllowedIps)
            {
                byte[] addressBytes = allowed.Address.GetAddressBytes();
                buffer[offset] = 0;
                Array.Copy(addressBytes, 0, buffer, offset, addressBytes.Length);
                WriteUInt16(buffer, offset + 16, allowed.IsIPv4 ? AddressFamilyIPv4 : AddressFamilyIPv6);
                buffer[offset + 18] = allowed.PrefixLength;
                WriteUInt32(buffer, offset + 20, 0);
                offset += AllowedIpSize;
            }
        }
        return buffer;
    }

    private void ParseInterfaceSetting(string key, string value)
    {
        switch (key.ToLowerInvariant())
        {
            case "privatekey":
                if (Interface.PrivateKey != null)
                    throw new WireGuardConfigException("duplicate Interface PrivateKey");
                Interface.PrivateKey = ParseKey(value, "Interface PrivateKey", allowZero: false);
                break;
            case "listenport":
                Interface.ListenPort = ParsePort(value, "ListenPort");
                break;
            case "address":
            case "addresses":
                foreach (string token in SplitList(value))
                    Interface.Addresses.Add(ParsePrefix(token, "Address"));
                break;
            case "dns":
                foreach (string token in SplitList(value))
                    Interface.Dns.Add(ParseAddress(token, "DNS"));
                break;
            case "mtu":
                if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int mtu) || mtu < 0 || mtu > 65535)
                    throw new WireGuardConfigException("invalid MTU");
                Interface.Mtu = mtu;
                break;
            case "table":
            case "saveconfig":
                break;
            default:
                throw new WireGuardConfigException($"unsupported Interface setting '{key}'");
        }
    }

    private static void ParsePeerSetting(WireGuardPeerConfig peer, string key, string value)
    {
        switch (key.ToLowerInvariant())
        {
            case "publickey":
                if (peer.PublicKey != null)
                    throw new WireGuardConfigException("duplicate Peer PublicKey");
                peer.PublicKey = ParseKey(value, "Peer PublicKey", allowZero: false);
                break;
            case "presharedkey":
                if (peer.PresharedKey != null)
                    throw new WireGuardConfigException("duplicate Peer PresharedKey");
                peer.PresharedKey = ParseKey(value, "Peer PresharedKey", allowZero: true);
                break;
            case "allowedips":
            case "allowedip":
                foreach (string token in SplitList(value))
                    peer.AllowedIps.Add(ParsePrefix(token, "AllowedIPs"));
                break;
            case "endpoint":
                if (peer.EndpointHost != null)
                    throw new WireGuardConfigException("duplicate Peer Endpoint");
                ParseEndpoint(peer, value);
                break;
            case "persistentkeepalive":
                peer.PersistentKeepalive = value.Equals("off", StringComparison.OrdinalIgnoreCase)
                    ? (ushort)0
                    : ParseSeconds(value, "PersistentKeepalive");
                break;
            default:
                throw new WireGuardConfigException($"unsupported Peer setting '{key}'");
        }
    }

    private void Deduplicate()
    {
        var addresses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Interface.Addresses.RemoveAll(a => !addresses.Add(a.ToString()));
        var dns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Interface.Dns.RemoveAll(d => !dns.Add(d.ToString()));
        foreach (WireGuardPeerConfig peer in Peers)
        {
            var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            peer.AllowedIps.RemoveAll(a => !allowed.Add(a.ToString()));
        }
    }

    private static IEnumerable<string> SplitList(string value) =>
        value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static byte[] ParseKey(string value, string field, bool allowZero)
    {
        if (value.Length == 0)
            throw new WireGuardConfigException($"{field} is empty");
        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(value);
        }
        catch (FormatException)
        {
            throw new WireGuardConfigException($"{field} is not valid base64");
        }
        if (bytes.Length != 32)
            throw new WireGuardConfigException($"{field} must be 32 bytes");
        if (!allowZero && bytes.All(b => b == 0))
            throw new WireGuardConfigException($"{field} must not be all zero");
        return bytes;
    }

    private static WireGuardIpPrefix ParsePrefix(string value, string field)
    {
        string text = value.Trim();
        if (text.Length == 0)
            throw new WireGuardConfigException($"{field} is empty");
        int slash = text.IndexOf('/');
        string addressText = slash >= 0 ? text[..slash].Trim() : text;
        IPAddress address = ParseAddress(addressText, field);
        int prefixLength = address.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
        if (slash >= 0)
        {
            string prefixText = text[(slash + 1)..].Trim();
            if (!int.TryParse(prefixText, NumberStyles.None, CultureInfo.InvariantCulture, out prefixLength))
                throw new WireGuardConfigException($"{field} has an invalid prefix length");
        }
        int max = address.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
        if (prefixLength < 0 || prefixLength > max)
            throw new WireGuardConfigException($"{field} prefix length is out of range");
        return new WireGuardIpPrefix(address, (byte)prefixLength);
    }

    private static IPAddress ParseAddress(string value, string field)
    {
        string text = value.Trim();
        if (text.Length == 0 || !IPAddress.TryParse(text, out IPAddress? address)
            || address == null || IsScoped(address))
            throw new WireGuardConfigException($"{field} contains an invalid IP address");
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        return address;
    }

    private static bool IsScoped(IPAddress address) => address.AddressFamily == AddressFamily.InterNetworkV6
        && address.ScopeId != 0;

    private static ushort ParsePort(string value, string field)
    {
        if (value.Equals("auto", StringComparison.OrdinalIgnoreCase))
            return 0;
        if (!ushort.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out ushort port))
            throw new WireGuardConfigException($"invalid {field}");
        return port;
    }

    private static ushort ParseSeconds(string value, string field)
    {
        if (!ushort.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out ushort seconds)
            || seconds > 65535)
        {
            throw new WireGuardConfigException($"invalid {field}");
        }
        return seconds;
    }

    private static void ParseEndpoint(WireGuardPeerConfig peer, string value)
    {
        string text = value.Trim();
        if (text.Length == 0)
            throw new WireGuardConfigException("Peer Endpoint is empty");
        string host;
        string portText;
        if (text[0] == '[')
        {
            int close = text.IndexOf(']');
            if (close <= 1 || close + 1 >= text.Length || text[close + 1] != ':')
                throw new WireGuardConfigException("invalid IPv6 Endpoint");
            host = text[1..close];
            portText = text[(close + 2)..];
        }
        else
        {
            int colon = text.LastIndexOf(':');
            if (colon <= 0 || colon != text.IndexOf(':') || colon == text.Length - 1)
                throw new WireGuardConfigException("Endpoint must be host:port (bracket IPv6 addresses)");
            host = text[..colon];
            portText = text[(colon + 1)..];
        }
        if (host.Length == 0 || host.Any(char.IsWhiteSpace))
            throw new WireGuardConfigException("invalid Endpoint host");
        if (!ushort.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out ushort port) || port == 0)
            throw new WireGuardConfigException("invalid Endpoint port");
        peer.EndpointHost = host;
        peer.EndpointPort = port;
    }

    private static void WriteEndPoint(byte[] buffer, int offset, IPAddress address, ushort port)
    {
        bool ipv4 = address.AddressFamily == AddressFamily.InterNetwork;
        WriteUInt16(buffer, offset, ipv4 ? AddressFamilyIPv4 : AddressFamilyIPv6);
        buffer[offset + 2] = (byte)(port >> 8);
        buffer[offset + 3] = (byte)port;
        byte[] bytes = address.GetAddressBytes();
        if (ipv4)
            Array.Copy(bytes, 0, buffer, offset + 4, 4);
        else
            Array.Copy(bytes, 0, buffer, offset + 8, 16);
    }

    private static void WriteUInt16(byte[] buffer, int offset, ushort value) =>
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(offset, 2), value);

    private static void WriteUInt32(byte[] buffer, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(offset, 4), value);
}
