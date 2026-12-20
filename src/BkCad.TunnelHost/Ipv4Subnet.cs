using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace BkCad.TunnelHost;

internal readonly record struct Ipv4Subnet(uint Network, int PrefixLength)
{
    public static bool TryParse(string? text, out Ipv4Subnet subnet)
    {
        subnet = default;
        string value = (text ?? "").Trim();
        if (value.Length == 0) return false;
        int slash = value.IndexOf('/');
        string addressText = slash >= 0 ? value[..slash].Trim() : value;
        int prefixLength = 32;
        if (slash >= 0
            && !int.TryParse(value[(slash + 1)..].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out prefixLength))
        {
            return false;
        }
        if (!IPAddress.TryParse(addressText, out IPAddress? address))
            return false;
        return TryFromAddress(address, prefixLength, out subnet);
    }

    public static bool TryFromAddress(IPAddress? address, int prefixLength, out Ipv4Subnet subnet)
    {
        subnet = default;
        if (address is null || address.AddressFamily != AddressFamily.InterNetwork)
            return false;
        if (prefixLength < 0 || prefixLength > 32)
            return false;
        byte[] bytes = address.GetAddressBytes();
        uint raw = ((uint)bytes[0] << 24) | ((uint)bytes[1] << 16) | ((uint)bytes[2] << 8) | bytes[3];
        subnet = new Ipv4Subnet(raw & MaskOf(prefixLength), prefixLength);
        return true;
    }

    public bool Overlaps(Ipv4Subnet other)
    {
        int bits = Math.Min(PrefixLength, other.PrefixLength);
        uint mask = MaskOf(bits);
        return (Network & mask) == (other.Network & mask);
    }

    public override string ToString()
    {
        uint value = Network;
        var address = new IPAddress([(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value]);
        return $"{address}/{PrefixLength}";
    }

    private static uint MaskOf(int prefixLength) =>
        prefixLength <= 0 ? 0u : uint.MaxValue << (32 - prefixLength);
}
