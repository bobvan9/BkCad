using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BkCad.Update;

public static class UpdateCommands
{
    public const string Ping = "ping";
    public const string Update = "update";
    public const string Proceed = "proceed";
    public const string Cancel = "cancel";
}

public static class UpdatePhases
{
    public const string Checking = "checking";
    public const string Downloading = "downloading";
    public const string Ready = "ready";
    public const string Installing = "installing";
}

public static class UpdateNoticeExitCodes
{
    public const int Ok = 0;
    public const int BadArguments = 2;
    public const int AlreadyRunning = 3;
    public const int Failed = 5;
}

public static class UpdateMessageTypes
{
    public const string Pong = "pong";
    public const string Status = "status";
    public const string Result = "result";
    public const string Error = "error";
}

public static class UpdateProtocol
{
    public const int Version = 2;
    public const int MinSupportedVersion = 1;
    public const int MaxRequestChars = 4096;

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Json);

    public static T? Deserialize<T>(string json) where T : class =>
        JsonSerializer.Deserialize<T>(json, Json);
}

public sealed class UpdateRequest
{
    public int Version { get; set; } = UpdateProtocol.Version;
    public string Command { get; set; } = "";
    public string? Reason { get; set; }
    /// <summary>Protocol 2+: the service pauses at Ready until the client sends proceed or cancel.</summary>
    public bool Hold { get; set; }
}

public sealed class UpdateMessage
{
    public string Type { get; set; } = "";
    public bool? Ok { get; set; }
    public string? Phase { get; set; }
    public string? ReleaseVersion { get; set; }
    public string? CurrentVersion { get; set; }
    public long Received { get; set; }
    public long Total { get; set; }
    public bool Updated { get; set; }
    public string? Error { get; set; }
    public string? ServiceVersion { get; set; }
}

public sealed record UpdateClientOutcome(bool Handled, bool Updated, string? ReleaseVersion, string? Error)
{
    /// <summary>The update service pipe could not be reached, so the caller may use the in-process updater.</summary>
    public static readonly UpdateClientOutcome Unavailable = new(false, false, null, null);
}
