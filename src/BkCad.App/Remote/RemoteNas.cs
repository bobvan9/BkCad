// Opens NAS folder shortcuts shown in the REMOTE workspace: picks the SMB
// address configured by the ERP server according to this PC's IPv4 addresses
// (specific prefix rules first, then the empty-prefix fallback) and opens the
// resulting UNC path in Windows File Explorer.

using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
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
        string[]? segments = SplitFolderSegments(folderPath);
        if (segments == null) return null;
        return @"\\" + cleanHost + @"\" + string.Join(@"\", segments);
    }

    /// <summary>Reduces a UNC folder path to \\host\share for an SMB connection.</summary>
    public static string? BuildShareRoot(string? uncPath)
    {
        string raw = (uncPath ?? "").Trim();
        if (!raw.StartsWith(@"\\", StringComparison.Ordinal)) return null;
        string rest = raw[2..];
        int hostEnd = rest.IndexOf('\\');
        if (hostEnd <= 0) return null;
        string host = rest[..hostEnd];
        if (!IsValidHost(host)) return null;
        string remainder = rest[(hostEnd + 1)..];
        int shareEnd = remainder.IndexOf('\\');
        string share = shareEnd < 0 ? remainder : remainder[..shareEnd];
        if (share.Length == 0 || share is "." or "..") return null;
        if (share.Any(ch => char.IsControl(ch) || ch is ':' or '*' or '?' or '"' or '<' or '>' or '|'))
            return null;
        return @"\\" + host + @"\" + share;
    }

    private static string[]? SplitFolderSegments(string? folderPath)
    {
        string[] segments = (folderPath ?? "").Trim().Replace('\\', '/')
            .Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0) return null;
        foreach (string segment in segments)
        {
            if (segment is "." or "..") return null;
            if (segment.Any(ch => char.IsControl(ch) || ch is ':' or '*' or '?' or '"' or '<' or '>' or '|'))
                return null;
        }
        return segments;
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

internal static class RemoteNasConnection
{
    internal const int ErrorSuccess = 0;
    internal const int ErrorAlreadyAssigned = 85;
    internal const int ErrorSessionCredentialConflict = 1219;

    private const uint ResourceGlobalNet = 2;
    private const uint ResourceTypeDisk = 1;
    private const uint ConnectUpdateProfile = 1;

    /// <summary>
    /// Connects to \\host\share with the signed-in ERP account's Samba credentials,
    /// remembering the connection in the Windows user profile so Explorer can open it.
    /// Returns a Win32 error code (0 on success).
    /// </summary>
    public static int Connect(string shareRoot, string username, string password)
    {
        if (!OperatingSystem.IsWindows()) return 50;
        var resource = BuildResource(shareRoot);
        return (int)WNetAddConnection2W(ref resource, password, username, ConnectUpdateProfile);
    }

    /// <summary>
    /// Tries the credentials or session Windows already has (saved credentials are used automatically)
    /// without prompting or persisting a new profile entry. Returns a Win32 error code (0 on success).
    /// </summary>
    public static int ConnectExisting(string shareRoot)
    {
        if (!OperatingSystem.IsWindows()) return 50;
        var resource = BuildResource(shareRoot);
        return (int)WNetAddConnection2W(ref resource, null, null, 0);
    }

    private static NetResource BuildResource(string shareRoot) => new()
    {
        Scope = ResourceGlobalNet,
        Type = ResourceTypeDisk,
        RemoteName = shareRoot,
    };

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NetResource
    {
        public uint Scope;
        public uint Type;
        public uint DisplayType;
        public uint Usage;
        public string? LocalName;
        public string? RemoteName;
        public string? Comment;
        public string? Provider;
    }

    [DllImport("mpr.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint WNetAddConnection2W(ref NetResource netResource, string? password,
        string? username, uint flags);
}

internal sealed class RemoteNasOpener
{
    private readonly Action<string> _open;
    private readonly Func<string, string, string, int> _connect;
    private readonly Func<string, int> _connectExisting;

    internal RemoteNasOpener(Action<string>? open = null, Func<string, string, string, int>? connect = null,
        Func<string, int>? connectExisting = null)
    {
        _open = open ?? ShellOpen;
        _connect = connect ?? RemoteNasConnection.Connect;
        _connectExisting = connectExisting ?? RemoteNasConnection.ConnectExisting;
    }

    public bool TryOpen(string uncPath, out string error) => TryOpen(uncPath, null, out error);

    /// <summary>
    /// Opens with Windows' existing credentials when they work, leaving the ERP credential
    /// request out of the path. When they do not, returns false with needsCredential set.
    /// </summary>
    public bool TryOpenExisting(string uncPath, out bool needsCredential, out string error)
    {
        needsCredential = false;
        error = "";
        string? shareRoot = RemoteNasRouting.BuildShareRoot(uncPath);
        if (shareRoot == null)
        {
            error = Loc.T("This NAS folder shortcut is invalid.");
            return false;
        }
        int code = _connectExisting(shareRoot);
        if (!IsUsable(code))
        {
            needsCredential = !IsUnreachable(code);
            if (!needsCredential) error = DescribeConnectError(code);
            return false;
        }
        return OpenCore(uncPath, out error);
    }

    public bool TryOpen(string uncPath, RemoteNasCredentialDto? credential, out string error)
    {
        if (credential is { } c)
        {
            string? shareRoot = RemoteNasRouting.BuildShareRoot(uncPath);
            if (shareRoot == null)
            {
                error = Loc.T("This NAS folder shortcut is invalid.");
                return false;
            }
            int code = _connect(shareRoot, c.Username, c.Password);
            if (!IsUsable(code))
            {
                error = DescribeConnectError(code);
                return false;
            }
        }
        return OpenCore(uncPath, out error);
    }

    private static bool IsUsable(int code) =>
        code is RemoteNasConnection.ErrorSuccess or RemoteNasConnection.ErrorAlreadyAssigned or
            RemoteNasConnection.ErrorSessionCredentialConflict;

    private static bool IsUnreachable(int code) => code is 53 or 67 or 1203 or 1231 or 1232;

    private bool OpenCore(string uncPath, out string error)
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

    private static string DescribeConnectError(int code) => code switch
    {
        5 => Loc.T("The NAS denied this ERP account access to the folder."),
        86 or 1326 => Loc.T("The NAS did not accept the ERP account user name or password. If you changed your ERP password recently, ask the administrator to sync it to the NAS."),
        53 or 67 or 1203 or 1231 or 1232 => Loc.T("The NAS cannot be reached. Check the network or VPN connection and try again."),
        _ => Loc.F("Windows could not connect to the NAS: {0}", new Win32Exception(code).Message),
    };

    private static void ShellOpen(string uncPath)
    {
        Process.Start(new ProcessStartInfo(uncPath) { UseShellExecute = true });
    }
}
