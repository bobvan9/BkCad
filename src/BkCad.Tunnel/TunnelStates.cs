// Tunnel state names shared by the privileged service protocol and the installer's
// conflict scan (compiled into both BkCad.TunnelHost and the setup custom action).

namespace BkCad.Tunnel;

public static class TunnelStates
{
    public const string Running = "running";
    public const string Stopped = "stopped";
    public const string StartPending = "startPending";
    public const string StopPending = "stopPending";
    public const string Paused = "paused";
    public const string NotFound = "notFound";
    public const string Unknown = "unknown";
}
