// The tunnel service runs as LocalSystem, so the configuration it is asked to
// load must not carry script hooks (PreUp/PostUp/PreDown/PostDown) that would
// execute arbitrary commands with that privilege. WireGuard's own parser also
// disables them unless an administrator opts in through the registry; this is
// the second lock on the broker side.

namespace BkCad.Tunnel;

public static class TunnelConfigPolicy
{
    public const int MaxConfigChars = 64 * 1024;

    private static readonly HashSet<string> ScriptKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "PreUp", "PostUp", "PreDown", "PostDown",
    };

    public static bool IsAcceptable(string? config, out string reason)
    {
        if (string.IsNullOrWhiteSpace(config))
        {
            reason = "empty";
            return false;
        }
        if (config.Length > MaxConfigChars)
        {
            reason = "too_large";
            return false;
        }
        bool interfaceSeen = false;
        bool peerSeen = false;
        bool inInterface = false;
        bool inPeer = false;
        foreach (string rawLine in config.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            if (line[0] == '[')
            {
                if (line[^1] != ']')
                {
                    reason = "bad_section";
                    return false;
                }
                string section = line[1..^1].Trim();
                inInterface = string.Equals(section, "Interface", StringComparison.OrdinalIgnoreCase);
                inPeer = string.Equals(section, "Peer", StringComparison.OrdinalIgnoreCase);
                if (!inInterface && !inPeer)
                {
                    reason = "unknown_section";
                    return false;
                }
                interfaceSeen |= inInterface;
                peerSeen |= inPeer;
                continue;
            }
            if (!inInterface && !inPeer)
            {
                reason = "outside_section";
                return false;
            }
            int eq = line.IndexOf('=');
            if (eq <= 0)
            {
                reason = "bad_line";
                return false;
            }
            string key = line[..eq].Trim();
            if (key.Length == 0)
            {
                reason = "bad_line";
                return false;
            }
            if (ScriptKeys.Contains(key))
            {
                reason = "script_not_allowed";
                return false;
            }
        }
        if (!interfaceSeen || !peerSeen)
        {
            reason = "missing_section";
            return false;
        }
        reason = "";
        return true;
    }
}
