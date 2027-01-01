// HTTP client for the ERP roaming endpoints (BkErp.Api): read/save the signed-in
// account's configuration and renew an expired access token within the API's
// 24-hour refresh window.

using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace BkCad.App.Roam;

internal sealed class RoamRemote
{
    public string UpdatedAt { get; init; } = "";
    public JsonObject Config { get; init; } = new();
}

internal sealed class RoamRefreshResult
{
    public string AccessToken { get; init; } = "";
    public string Username { get; init; } = "";
}

internal sealed class RoamUnauthorizedException : Exception
{
    public RoamUnauthorizedException() : base("ERP session is no longer accepted.") { }
}

internal sealed class RoamClient
{
    private readonly HttpClient _http;
    private readonly string _baseUrl;

    public RoamClient(HttpClient http, string baseUrl)
    {
        _http = http;
        _baseUrl = baseUrl.TrimEnd('/');
    }

    public static string DefaultBaseUrl
    {
        get
        {
            var env = Environment.GetEnvironmentVariable("BkCad_ERP_API");
            return string.IsNullOrWhiteSpace(env) ? "https://api.bkerp.cn" : env.Trim();
        }
    }

    public async Task<RoamRemote?> GetAsync(string token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, _baseUrl + "/BkCad/Get/Config");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new RoamUnauthorizedException();
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var root = JsonNode.Parse(text) as JsonObject ?? throw new JsonException("Unexpected roaming response.");
        var updatedAt = root["updatedAt"] is JsonValue uv && uv.TryGetValue<string>(out var u) ? u : "";
        var config = root["config"] as JsonObject ?? throw new JsonException("Unexpected roaming config.");
        return new RoamRemote { UpdatedAt = updatedAt, Config = (JsonObject)config.DeepClone() };
    }

    public async Task<string> SaveAsync(string token, JsonObject payload, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, _baseUrl + "/BkCad/Post/Config");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var body = new JsonObject { ["config"] = payload.DeepClone() };
        request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new RoamUnauthorizedException();
        response.EnsureSuccessStatusCode();
        var root = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false)) as JsonObject;
        return root?["updatedAt"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
    }

    /// <summary>
    /// Revokes the access token at the API (POST /User/Post/Logout). Best effort: the
    /// endpoint is idempotent, so a token that is already gone is not an error; only a
    /// transport failure or a server error is reported back as false.
    /// </summary>
    public async Task<bool> LogoutAsync(string token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, _baseUrl + "/User/Post/Logout");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
        using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        return response.IsSuccessStatusCode;
    }

    /// <summary>Renews the access token; null when the server rejected the old token.</summary>
    public async Task<RoamRefreshResult?> RefreshAsync(string token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, _baseUrl + "/User/Post/RefreshToken");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
        using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return null;
        try
        {
            var root = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false)) as JsonObject;
            var access = root?["accessToken"] is JsonValue av && av.TryGetValue<string>(out var a) ? a : "";
            var username = root?["username"] is JsonValue uv && uv.TryGetValue<string>(out var u) ? u : "";
            return access.Length == 0 ? null : new RoamRefreshResult { AccessToken = access, Username = username };
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            AppLog.Warn("Roam: token refresh response was not understood.", ex);
            return null;
        }
    }
}
