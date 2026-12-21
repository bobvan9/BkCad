// Opens NAS folder shortcuts shown in the REMOTE workspace: picks the SMB
// address configured by the ERP server according to this PC's IPv4 addresses
// (specific prefix rules first, then the empty-prefix fallback) and opens the
// resulting UNC path in Windows File Explorer.

using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using BkCad.Editor;

namespace BkCad.App.Remote;

internal static class RemoteNasRouting
{
    public static bool IsValidHost(string? value)
    {
        string host = (value ?? "").Trim();
        if (host.Length == 0 || host.Length > 255) return false;
        if (host.Any(ch => char.IsWhiteSpace(ch) || char.IsControl(ch) || ch is '/' or '\\' or ':' or '@')) return false;
        return Uri.CheckHostName(host) != UriHostNameType.Unknown;
    }

    /// <summary>
    /// Picks the SMB host for this PC: non-empty prefix rules in server order
    /// first, then the first empty-prefix fallback. Returns "" when none applies.
    /// </summary>
    public static string SelectHost(IReadOnlyList<RemoteNasAddressDto> addresses, IReadOnlyList<string> localIPv4Addresses)
    {
        foreach (var option in addresses)
        {
            string prefix = (option.LocalPrefix ?? "").Trim();
            if (prefix.Length == 0 || !IsValidHost(option.Host)) continue;
            foreach (string local in localIPv4Addresses)
            {
                if ((local ?? "").Trim().StartsWith(prefix, StringComparison.Ordinal))
                    return option.Host.Trim();
            }
        }
        foreach (var option in addresses)
        {
            if ((option.LocalPrefix ?? "").Trim().Length == 0 && IsValidHost(option.Host))
                return option.Host.Trim();
        }
        return "";
    }

    /// <summary>Builds \\host\share[\subfolder] from a validated host and NAS relative path.</summary>
    public static string? BuildUncPath(string? host, string? folderPath)
    {
        string cleanHost = (host ?? "").Trim();
        if (!IsValidHost(cleanHost)) return null;
        string[] segments = (folderPath ?? "").Trim().Replace('\\', '/')
            .Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0) return null;
        foreach (string segment in segments)
        {
            if (segment is "." or "..") return null;
            if (segment.Any(ch => char.IsControl(ch) || ch is ':' or '*' or '?' or '"' or '<' or '>' or '|'))
                return null;
        }
        return @"\\" + cleanHost + @"\" + string.Join(@"\", segments);
    }
}

internal static class RemoteNasNetwork
{
    /// <summary>Non-loopback IPv4 addresses of active network interfaces (LAN, Wi-Fi, VPN).</summary>
    public static IReadOnlyList<string> LocalIPv4Addresses()
    {
        var result = new List<string>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    if (IPAddress.IsLoopback(unicast.Address)) continue;
                    string ip = unicast.Address.ToString();
                    if (ip.Length > 0 && !result.Contains(ip)) result.Add(ip);
                }
            }
        }
        catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException)
        {
            AppLog.Warn("Remote: could not enumerate local IPv4 addresses.", ex);
        }
        return result;
    }
}

internal sealed class RemoteNasOpener
{
    private readonly Action<string> _open;

    internal RemoteNasOpener(Action<string>? open = null) => _open = open ?? ShellOpen;

    public bool TryOpen(string uncPath, out string error)
    {
        try
        {
            _open(uncPath);
            error = "";
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            error = ex.Message;
            return false;
        }
    }

    private static void ShellOpen(string uncPath)
    {
        Process.Start(new ProcessStartInfo(uncPath) { UseShellExecute = true });
    }
}
