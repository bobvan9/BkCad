// Wire protocol between BkCad and the privileged BkCadTunnelManager service:
// one UTF-8 JSON line request and one response line per named pipe connection.

using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BkCad.Tunnel;

public static class TunnelProtocol
{
    public const string PipeName = "BkCad.TunnelManager";
    public const int Version = 1;

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Json);

    public static T? Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Json);
}

public static class TunnelCommands
{
    public const string Ping = "ping";
    public const string Apply = "apply";
    public const string Status = "status";
    public const string Start = "start";
    public const string Stop = "stop";
    public const string Remove = "remove";
    public const string Reconcile = "reconcile";
}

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

public static class TunnelErrorCodes
{
    public const string Unavailable = "unavailable";
    public const string InvalidRequest = "invalid_request";
    public const string InvalidName = "invalid_name";
    public const string InvalidConfig = "invalid_config";
    public const string NotFound = "not_found";
    public const string Foreign = "foreign";
    public const string StartFailed = "start_failed";
    public const string ServiceError = "service_error";
    public const string Unsupported = "unsupported";
    public const string Timeout = "timeout";
}

public sealed class TunnelRequest
{
    public int Version { get; set; } = TunnelProtocol.Version;
    public string Command { get; set; } = "";
    public string? Name { get; set; }
    public string? Config { get; set; }
}

public sealed class TunnelStateDto
{
    public string Name { get; set; } = "";
    public string State { get; set; } = TunnelStates.Unknown;
    public bool Foreign { get; set; }
    public long RxBytes { get; set; }
    public long TxBytes { get; set; }
    public long LastHandshakeUnix { get; set; }
    public string Detail { get; set; } = "";
}

public sealed class TunnelResponse
{
    public bool Ok { get; set; }
    public string? Code { get; set; }
    public string? Error { get; set; }
    public bool Started { get; set; }
    public TunnelStateDto? Tunnel { get; set; }
    public List<TunnelStateDto>? Tunnels { get; set; }
    public int Version { get; set; } = TunnelProtocol.Version;
}
