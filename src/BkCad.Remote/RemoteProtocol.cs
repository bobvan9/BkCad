// Wire protocol between BkCad and the privileged BKRemoteHost service:
// one UTF-8 JSON line request and one response line per named pipe connection.

using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BkCad.Remote;

public static class RemoteProtocol
{
    public const string PipeName = "BkCad.RemoteHost";
    public const int Version = 1;

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Json);

    public static T? Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Json);
}

public static class RemoteCommands
{
    public const string Ping = "ping";
    public const string Status = "status";
    public const string GetId = "getId";
    public const string Configure = "configure";
    public const string Restart = "restart";
    public const string LinkHost = "linkHost";
}

public static class RemoteErrorCodes
{
    public const string Unavailable = "unavailable";
    public const string InvalidRequest = "invalid_request";
    public const string InvalidConfig = "invalid_config";
    public const string ServiceError = "service_error";
    public const string Unsupported = "unsupported";
    public const string Timeout = "timeout";
    public const string TunnelMissing = "tunnel_missing";
}

public sealed class RemoteRequest
{
    public int Version { get; set; } = RemoteProtocol.Version;
    public string Command { get; set; } = "";
    public string? Password { get; set; }
    public string? Server { get; set; }
    public string? Relay { get; set; }
    public string? Key { get; set; }
    public int? HostId { get; set; }
    public string? ApiBaseUrl { get; set; }
}

public sealed class RemoteStatusDto
{
    public string State { get; set; } = "unknown";
    public bool Ready { get; set; }
    public string RustDeskId { get; set; } = "";
    public string Version { get; set; } = "";
    public string Server { get; set; } = "";
    public string Relay { get; set; } = "";
    public bool Configured { get; set; }
    public string ConfigStamp { get; set; } = "";
    public bool ServerRunning { get; set; }
    public int SessionId { get; set; }
    public string RuntimeDir { get; set; } = "";
    public string ViewerExe { get; set; } = "";
    public string Detail { get; set; } = "";
}

public sealed class RemoteResponse
{
    public bool Ok { get; set; }
    public string? Code { get; set; }
    public string? Error { get; set; }
    public RemoteStatusDto? Status { get; set; }
    public int Version { get; set; } = RemoteProtocol.Version;
}
