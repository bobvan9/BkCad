// Client for the ERP remote-assistance endpoints (BkErp.Api /Remote/...):
// registers this PC as a remote host under the signed-in ERP account, keeps it
// online with heartbeats and lists the hosts the account may see or manage.
// Uses the roaming session's access token; do not send X-Client-Version (the
// API's version gate would reject the client with HTTP 426).

using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BkCad.App.Roam;
using BkCad.Editor;

namespace BkCad.App.Remote;

internal sealed class RemoteApiException : Exception
{
    public string Code { get; }

    public RemoteApiException(string code, string message) : base(message)
    {
        Code = code;
    }
}

internal sealed record RemoteHostRowDto(
    int Id, string RustDeskId, string Name, string ComputerName, string Platform,
    int OwnerUserId, string OwnerUsername, bool RemoteEnabled, bool CanControl, bool Online,
    DateTime? LastSeenAt, string Note, string Password, bool IsOwn, bool Hidden,
    bool IsFixed = false, bool Locked = false)
{
    public bool IsWindows => string.Equals(Platform, "windows", StringComparison.OrdinalIgnoreCase);

    public string PlatformLabel => Platform.Length == 0 ? "" : char.ToUpperInvariant(Platform[0]) + Platform[1..];
}

internal sealed record RemoteHostsReply(
    IReadOnlyList<RemoteHostRowDto> Hosts, bool IsAdmin, string Server, string ServerKey);

internal sealed record RemoteRegisterReply(
    int HostId, string Name, string ComputerName, string RustDeskId, string Platform, bool RemoteEnabled,
    bool CanControl, string Password, bool IsAdmin, string OwnerUsername,
    string Server, string ServerKey, bool Created, bool Reassigned);

internal sealed record RemoteHeartbeatReply(int HostId, bool RemoteEnabled, bool CanControl, DateTime? LastSeenAt);

internal sealed record RemoteNasFolderDto(string Name, string Path);

internal sealed record RemoteNasAddressDto(string LocalPrefix, string Host);

internal sealed record RemoteNasCredentialDto(string Username, string Password);

internal sealed record RemoteNasReply(
    IReadOnlyList<RemoteNasFolderDto> Folders, IReadOnlyList<RemoteNasAddressDto> Addresses);

internal sealed class ErpRemoteClient
{
    public static ErpRemoteClient Shared { get; } = new();

    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);

    private readonly HttpClient _http;
    private readonly string _baseUrl;
    private readonly Func<string?> _token;
    private readonly Func<string, CancellationToken, Task<string?>> _renew;

    internal string BaseUrl => _baseUrl;

    internal ErpRemoteClient() : this(
        SharedHttpClient(),
        RoamClient.DefaultBaseUrl,
        () => RoamService.Shared.AccessToken,
        RoamService.Shared.RenewAccessTokenAsync)
    {
    }

    internal ErpRemoteClient(
        HttpClient http, string baseUrl, Func<string?> token, Func<string, CancellationToken, Task<string?>> renew)
    {
        _http = http;
        _baseUrl = baseUrl.TrimEnd('/');
        _token = token;
        _renew = renew;
    }

    private static HttpClient SharedHttpClient() => new(new SocketsHttpHandler
    {
        ConnectTimeout = TimeSpan.FromSeconds(10),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    })
    {
        Timeout = Timeout.InfiniteTimeSpan,
    };

    private static string MachinePayload(RemoteMachineInfo machine, string rustDeskId, string version) =>
        new JsonObject
        {
            ["machineId"] = machine.MachineId,
            ["hardwareId"] = machine.HardwareId,
            ["computerName"] = machine.ComputerName,
            ["platform"] = machine.Platform,
            ["rustDeskId"] = rustDeskId,
            ["version"] = version,
        }.ToJsonString();

    /// <summary>Registers (or refreshes) this PC as a remote host of the signed-in account.</summary>
    public Task<RemoteRegisterReply> RegisterAsync(RemoteMachineInfo machine, string rustDeskId, string version,
        CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "/Remote/Post/Register",
            MachinePayload(machine, rustDeskId, version), ParseRegister, ct);

    /// <summary>Explicitly rebinds this PC to the signed-in account; the server rotates the host password.</summary>
    public Task<RemoteRegisterReply> RebindAsync(RemoteMachineInfo machine, string rustDeskId, string version,
        CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "/Remote/Post/Rebind",
            MachinePayload(machine, rustDeskId, version), ParseRegister, ct);

    public Task<RemoteHeartbeatReply> HeartbeatAsync(int hostId, string rustDeskId, CancellationToken ct = default)
    {
        var payload = new JsonObject
        {
            ["hostId"] = hostId,
            ["rustDeskId"] = rustDeskId,
        }.ToJsonString();
        return SendAsync(HttpMethod.Post, "/Remote/Post/Heartbeat", payload, ParseHeartbeat, ct);
    }

    public Task<RemoteHostsReply> GetHostsAsync(CancellationToken ct = default) =>
        SendAsync(HttpMethod.Get, "/Remote/Get/Hosts", null, ParseHosts, ct);

    public Task<RemoteNasReply> GetNasAsync(CancellationToken ct = default) =>
        SendAsync(HttpMethod.Get, "/Remote/Get/Nas", null, ParseNas, ct);

    public Task<RemoteNasCredentialDto> GetNasCredentialAsync(CancellationToken ct = default) =>
        SendAsync(HttpMethod.Get, "/Remote/Get/NasCredential", null, ParseNasCredential, ct);

    /// <summary>Hides or shows one of the signed-in user's own hosts for other ERP users.</summary>
    public Task<RemoteHostRowDto> UpdateHostVisibilityAsync(int id, bool hidden, CancellationToken ct = default)
    {
        var payload = new JsonObject { ["id"] = id, ["hidden"] = hidden }.ToJsonString();
        return SendAsync(HttpMethod.Post, "/Remote/Patch/HostVisibility", payload, ParseHost, ct);
    }

    /// <summary>Admin update of one host; null fields are left unchanged, an empty note clears it.</summary>
    public Task<RemoteHostRowDto> UpdateHostAsync(int id, bool? remoteEnabled, string? name, string? note,
        CancellationToken ct = default)
    {
        var payload = new JsonObject { ["id"] = id };
        if (remoteEnabled is bool enabled) payload["remoteEnabled"] = enabled;
        if (name != null) payload["name"] = name;
        if (note != null) payload["note"] = note;
        return SendAsync(HttpMethod.Post, "/Remote/Patch/Host", payload.ToJsonString(), ParseHost, ct);
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string path, string? json, Func<JsonObject, T> parse,
        CancellationToken ct)
    {
        var token = _token();
        if (string.IsNullOrEmpty(token))
            throw new RemoteApiException("not_signed_in",
                Loc.T("Sign in to the ERP workspace first to use remote assistance."));

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(RequestTimeout);

        var (status, body) = await SendOnceAsync(method, path, json, token, timeout.Token).ConfigureAwait(false);
        if (status == HttpStatusCode.Unauthorized)
        {
            var renewed = await _renew(token, timeout.Token).ConfigureAwait(false);
            if (string.IsNullOrEmpty(renewed)) throw SessionExpired();
            (status, body) = await SendOnceAsync(method, path, json, renewed, timeout.Token).ConfigureAwait(false);
            if (status == HttpStatusCode.Unauthorized) throw SessionExpired();
        }

        if ((int)status is < 200 or > 299)
        {
            if (TryReadErrorMessage(body, out var message))
                throw new RemoteApiException("erp_" + (int)status, message);
            throw new RemoteApiException("http_" + (int)status,
                Loc.F("The ERP server returned HTTP {0}.", (int)status));
        }

        JsonObject root;
        try
        {
            root = JsonNode.Parse(body) as JsonObject ?? throw new JsonException("Expected a JSON object.");
        }
        catch (JsonException)
        {
            throw new RemoteApiException("bad_response",
                Loc.T("The ERP server returned an unexpected response."));
        }
        return parse(root);
    }

    private async Task<(HttpStatusCode Status, string Body)> SendOnceAsync(HttpMethod method, string path,
        string? json, string token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, _baseUrl + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (json != null) request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return (response.StatusCode, body);
    }

    private static RemoteApiException SessionExpired() =>
        new("unauthorized",
            Loc.T("The ERP sign-in has expired. Sign in again in the ERP workspace."));

    private static bool TryReadErrorMessage(string body, out string message)
    {
        message = "";
        try
        {
            var node = JsonNode.Parse(body);
            if (node is JsonValue value && value.TryGetValue<string>(out var text))
            {
                message = text;
                return message.Length > 0;
            }
            if (node is JsonObject root)
            {
                message = Text(root, "message");
                if (message.Length == 0) message = Text(root, "title");
                if (message.Length == 0 && root["error"] is JsonObject error) message = Text(error, "message");
                return message.Length > 0;
            }
        }
        catch (JsonException)
        {
            // Not a JSON error body; the HTTP status message is used instead.
        }
        return false;
    }

    private static RemoteRegisterReply ParseRegister(JsonObject root) => new(
        Int(root, "hostId"),
        Text(root, "name"),
        Text(root, "computerName"),
        Text(root, "rustDeskId"),
        Text(root, "platform"),
        Flag(root, "remoteEnabled"),
        Flag(root, "canControl"),
        Text(root, "password"),
        Flag(root, "isAdmin"),
        Text(root, "ownerUsername"),
        Text(root, "server"),
        Text(root, "serverKey"),
        Flag(root, "created"),
        Flag(root, "reassigned"));

    private static RemoteHeartbeatReply ParseHeartbeat(JsonObject root) => new(
        Int(root, "hostId"),
        Flag(root, "remoteEnabled"),
        Flag(root, "canControl"),
        Date(root, "lastSeenAt"));

    private static RemoteHostsReply ParseHosts(JsonObject root)
    {
        var hosts = new List<RemoteHostRowDto>();
        if (root["hosts"] is JsonArray arr)
            foreach (var n in arr)
                if (n is JsonObject o) hosts.Add(ParseHost(o));
        return new RemoteHostsReply(
            hosts,
            Flag(root, "isAdmin"),
            Text(root, "server"),
            Text(root, "serverKey"));
    }

    private static RemoteHostRowDto ParseHost(JsonObject o) => new(
        Int(o, "id"),
        Text(o, "rustDeskId"),
        Text(o, "name"),
        Text(o, "computerName"),
        Text(o, "platform"),
        Int(o, "ownerUserId"),
        Text(o, "ownerUsername"),
        Flag(o, "remoteEnabled"),
        Flag(o, "canControl"),
        Flag(o, "online"),
        Date(o, "lastSeenAt"),
        Text(o, "note"),
        Text(o, "password"),
        Flag(o, "isOwn"),
        Flag(o, "hidden"),
        Flag(o, "isFixed"),
        Flag(o, "locked"));

    private static RemoteNasReply ParseNas(JsonObject root)
    {
        var folders = new List<RemoteNasFolderDto>();
        if (root["folders"] is JsonArray folderArray)
        {
            foreach (var node in folderArray)
            {
                if (node is not JsonObject o) continue;
                string name = Text(o, "name").Trim();
                if (name.Length == 0) continue;
                string path = Text(o, "path").Trim();
                folders.Add(new RemoteNasFolderDto(name, path.Length > 0 ? path : name));
            }
        }
        var addresses = new List<RemoteNasAddressDto>();
        if (root["addresses"] is JsonArray addressArray)
        {
            foreach (var node in addressArray)
            {
                if (node is not JsonObject o) continue;
                string host = Text(o, "host").Trim();
                if (!RemoteNasRouting.IsValidHost(host)) continue;
                addresses.Add(new RemoteNasAddressDto(Text(o, "localPrefix").Trim(), host));
            }
        }
        return new RemoteNasReply(folders, addresses);
    }

    private static RemoteNasCredentialDto ParseNasCredential(JsonObject root)
    {
        string username = Text(root, "username").Trim().ToLowerInvariant();
        string password = Text(root, "password");
        if (username.Length == 0 || password.Length == 0 ||
            username.Any(ch => char.IsWhiteSpace(ch) || char.IsControl(ch)))
        {
            throw new RemoteApiException("bad_response", Loc.T("The ERP server did not return valid NAS credentials."));
        }
        return new RemoteNasCredentialDto(username, password);
    }

    private static string Text(JsonObject obj, string name) =>
        obj[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    private static int Int(JsonObject obj, string name)
    {
        if (obj[name] is not JsonValue v) return 0;
        if (v.TryGetValue<int>(out var i)) return i;
        if (v.TryGetValue<double>(out var d)) return (int)d;
        return 0;
    }

    private static bool Flag(JsonObject obj, string name) =>
        obj[name] is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    private static DateTime? Date(JsonObject obj, string name) =>
        obj[name] is JsonValue v && v.TryGetValue<string>(out var s) &&
        DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt)
            ? dt
            : null;
}
