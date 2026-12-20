// Tunnel names follow the rules of WireGuard for Windows (conf/name.go): the
// service is named WireGuardTunnel$<name> and the tunnel library derives that
// name from the configuration file name, so any name reaching the engine must
// satisfy the same grammar.

using System.Text;

namespace BkCad.Tunnel;

public static class TunnelName
{
    public const int MaxLength = 32;

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    public static bool IsValid(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > MaxLength) return false;
        if (name[0] == '.' || name[^1] == '.') return false;
        foreach (char ch in name)
            if (!IsAllowed(ch)) return false;
        int dot = name.IndexOf('.');
        string stem = dot < 0 ? name : name[..dot];
        return !ReservedNames.Contains(stem);
    }

    /// <summary>
    /// Maps an ERP device name to a valid tunnel name. Valid names pass through
    /// unchanged; other characters collapse into '-', and a peer based fallback
    /// is used when nothing usable remains.
    /// </summary>
    public static string FromDevice(string? deviceName, int peerId)
    {
        string raw = (deviceName ?? "").Trim();
        var sb = new StringBuilder(Math.Min(raw.Length, MaxLength + 1));
        foreach (char ch in raw)
        {
            if (IsAllowed(ch))
            {
                sb.Append(ch);
            }
            else if (sb.Length > 0 && sb[^1] != '-')
            {
                sb.Append('-');
            }
            if (sb.Length > MaxLength) break;
        }
        string name = sb.ToString().Trim('-', '.');
        if (name.Length > MaxLength) name = name[..MaxLength].TrimEnd('-', '.');
        return IsValid(name) ? name : "peer-" + peerId;
    }

    private static bool IsAllowed(char ch) =>
        ch is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9')
            or '_' or '=' or '+' or '.' or '-';
}
