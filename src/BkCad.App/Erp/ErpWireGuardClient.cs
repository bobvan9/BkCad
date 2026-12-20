// Client for the ERP WireGuard self-provisioning endpoint (BkErp.Api
// /WireGuard/Post/Client): registers this PC under the signed-in ERP account
// (or links it to an ERP device matching one of its WireGuard tunnels) and
// returns the generated client configuration. Uses the roaming session's
// access token; do not send X-Client-Version (the API's version gate would
// reject the client with HTTP 426).

using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BkCad.App.Roam;
using BkCad.Editor;

namespace BkCad.App.Erp;

internal sealed class WireGuardApiException : Exception
{
    public string Code { get; }

    public WireGuardApiException(string code, string message) : base(message)
    {
        Code = code;
    }
}

internal sealed record WireGuardClientReply(
    int PeerId, string Name, string AllowedIp, bool Created, bool Adopted, string Config, string Gateway = "");

internal sealed class ErpWireGuardClient
{
    public static ErpWireGuardClient Shared { get; } = new();

    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);

    private readonly HttpClient _http;
    private readonly string _baseUrl;
    private readonly Func<string?> _token;
    private readonly Func<string, CancellationToken, Task<string?>> _renew;

    internal ErpWireGuardClient() : this(
        SharedHttpClient(),
        RoamClient.DefaultBaseUrl,
        () => RoamService.Shared.AccessToken,
        RoamService.Shared.RenewAccessTokenAsync)
    {
    }

    internal ErpWireGuardClient(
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

    /// <summary>Registers or reuses this PC's ERP WireGuard device and returns its client configuration.</summary>
    public async Task<WireGuardClientReply> ProvisionAsync(
        string machineId, string hardwareId, string computerName, IReadOnlyList<string> tunnelNames,
        CancellationToken ct = default)
    {
        var tunnels = new JsonArray();
        foreach (var name in tunnelNames) tunnels.Add(name);
        var payload = new JsonObject
        {
            ["machineId"] = machineId,
            ["hardwareId"] = hardwareId,
            ["computerName"] = computerName,
            ["tunnelNames"] = tunnels,
        }.ToJsonString();

        var token = _token();
        if (string.IsNullOrEmpty(token))
            throw new WireGuardApiException("not_signed_in",
                Loc.T("Sign in to ERP with \"Remember me\" to receive this PC's WireGuard configuration."));

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(RequestTimeout);

        var (status, body) = await SendOnceAsync(payload, token, timeout.Token).ConfigureAwait(false);
        if (status == HttpStatusCode.Unauthorized)
        {
            var renewed = await _renew(token, timeout.Token).ConfigureAwait(false);
            if (string.IsNullOrEmpty(renewed)) throw SessionExpired();
            (status, body) = await SendOnceAsync(payload, renewed, timeout.Token).ConfigureAwait(false);
            if (status == HttpStatusCode.Unauthorized) throw SessionExpired();
        }

        if ((int)status is < 200 or > 299)
        {
            if (TryReadErrorMessage(body, out var message))
                throw new WireGuardApiException("erp_" + (int)status, message);
            throw new WireGuardApiException("http_" + (int)status,
                Loc.F("The ERP server returned HTTP {0}.", (int)status));
        }

        return ParseReply(body);
    }

    private async Task<(HttpStatusCode Status, string Body)> SendOnceAsync(string json, string token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, _baseUrl + "/WireGuard/Post/Client");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return (response.StatusCode, body);
    }

    private static WireGuardApiException SessionExpired() =>
        new("unauthorized",
            Loc.T("The ERP sign-in has expired. Sign in again in the ERP workspace with \"Remember me\"."));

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

    internal static WireGuardClientReply ParseReply(string body)
    {
        JsonObject root;
        try
        {
            root = JsonNode.Parse(body) as JsonObject ?? throw new JsonException("Expected a JSON object.");
        }
        catch (JsonException)
        {
            throw new WireGuardApiException("bad_response",
                Loc.T("The ERP server returned an unexpected response."));
        }
        return new WireGuardClientReply(
            (int)Number(root, "peerId"),
            Text(root, "name"),
            Text(root, "allowedIp"),
            Flag(root, "created"),
            Flag(root, "adopted"),
            Text(root, "config"),
            Text(root, "gateway"));
    }

    private static string Text(JsonObject obj, string name) =>
        obj[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    private static double Number(JsonObject obj, string name) =>
        obj[name] is JsonValue v && v.TryGetValue<double>(out var d) ? d : 0;

    private static bool Flag(JsonObject obj, string name) =>
        obj[name] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
}
