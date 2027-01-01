// Credential check for the BkCad sign-in dialog. The account is the ERP account:
// BkCad asks the ERP API to verify it and keeps the access token itself, so the
// ERP workspace opens already signed in instead of being the place where people
// log in. Endpoint: POST {api}/User/Post/Login with {"username","password"} →
// {"accessToken","username","displayName","avatarUrl"}; 401/403 with a message
// when the account or the password is wrong.

using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BkCad.App.Roam;

namespace BkCad.App.Account;

internal sealed class SignInResult
{
    public bool Ok { get; init; }
    public string AccessToken { get; init; } = "";
    public string Username { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string AvatarUrl { get; init; } = "";
    public string Error { get; init; } = "";

    public static SignInResult Failure(string error) => new() { Ok = false, Error = error };
}

/// <summary>The signed-in account as the ERP describes it right now (GET /User/Get/Me).</summary>
internal sealed class ErpProfile
{
    public bool Ok { get; init; }
    /// <summary>The token was rejected: the session is over, not merely unreachable.</summary>
    public bool Unauthorized { get; init; }
    public string Username { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string AvatarUrl { get; init; } = "";
}

internal sealed class ErpAuthClient
{
    /// <summary>The ERP API route that checks a username and password.</summary>
    internal const string LoginPath = "/User/Post/Login";

    /// <summary>The ERP API route that describes the signed-in account.</summary>
    internal const string MePath = "/User/Get/Me";

    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        ConnectTimeout = TimeSpan.FromSeconds(5),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    })
    {
        Timeout = TimeSpan.FromSeconds(20),
    };

    private readonly string _baseUrl;

    public ErpAuthClient(string? baseUrl = null)
    {
        _baseUrl = (string.IsNullOrWhiteSpace(baseUrl) ? RoamClient.DefaultBaseUrl : baseUrl!).TrimEnd('/');
    }

    public static ErpAuthClient Shared { get; } = new();

    /// <summary>Verifies the ERP account and returns its access token; never throws for a wrong password.</summary>
    public async Task<SignInResult> LoginAsync(string username, string password, CancellationToken ct = default)
    {
        username = (username ?? "").Trim();
        if (username.Length == 0) return SignInResult.Failure("Enter the account name.");
        if (string.IsNullOrEmpty(password)) return SignInResult.Failure("Enter the password.");

        var body = new JsonObject { ["username"] = username, ["password"] = password };
        using var request = new HttpRequestMessage(HttpMethod.Post, _baseUrl + LoginPath)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        HttpResponseMessage response;
        try
        {
            response = await Http.SendAsync(request, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return SignInResult.Failure("The ERP server did not answer in time.");
        }
        catch (HttpRequestException ex)
        {
            AppLog.Warn("Sign-in: the ERP server could not be reached.", ex);
            return SignInResult.Failure("Cannot reach the ERP server: " + ex.Message);
        }

        using (response)
        {
            string text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                AppLog.Info($"Sign-in: the ERP server rejected the account '{username}' ({response.StatusCode}).");
                return SignInResult.Failure(MessageOf(text) ?? "The account or the password is not correct.");
            }
            if (!response.IsSuccessStatusCode)
            {
                AppLog.Warn($"Sign-in: the ERP server answered {(int)response.StatusCode} {response.StatusCode}.");
                return SignInResult.Failure(MessageOf(text)
                    ?? $"The ERP server refused the sign-in ({(int)response.StatusCode}).");
            }

            JsonObject? root;
            try { root = JsonNode.Parse(text) as JsonObject; }
            catch (JsonException) { root = null; }
            string token = StringOf(root, "accessToken");
            if (token.Length == 0)
            {
                AppLog.Warn("Sign-in: the ERP server answered 200 without an access token.");
                return SignInResult.Failure("The ERP server did not return a session token.");
            }
            string user = StringOf(root, "username");
            return new SignInResult
            {
                Ok = true,
                AccessToken = token,
                Username = user.Length > 0 ? user.ToLowerInvariant() : username.ToLowerInvariant(),
                DisplayName = StringOf(root, "displayName"),
                AvatarUrl = StringOf(root, "avatarUrl"),
            };
        }
    }

    /// <summary>
    /// Reads the account behind a saved token: name and the current avatar link. The login reply
    /// carries a signed avatar URL that expires, so this is what keeps the title bar picture alive
    /// across restarts. Never throws: an unreachable server simply leaves the saved values alone.
    /// </summary>
    public async Task<ErpProfile> MeAsync(string token, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(token)) return new ErpProfile();
        using var request = new HttpRequestMessage(HttpMethod.Get, _baseUrl + MePath);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        try
        {
            using var response = await Http.SendAsync(request, ct).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                AppLog.Info("Account: the saved ERP session was rejected (" + (int)response.StatusCode + ").");
                return new ErpProfile { Unauthorized = true };
            }
            if (!response.IsSuccessStatusCode)
            {
                AppLog.Warn($"Account: the ERP described the account with {(int)response.StatusCode}.");
                return new ErpProfile();
            }
            string text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            JsonObject? root;
            try { root = JsonNode.Parse(text) as JsonObject; }
            catch (JsonException) { root = null; }
            return new ErpProfile
            {
                Ok = true,
                Username = StringOf(root, "username"),
                DisplayName = StringOf(root, "displayName"),
                AvatarUrl = StringOf(root, "avatarUrl"),
            };
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
        {
            AppLog.Warn("Account: the ERP account could not be read.", ex);
            return new ErpProfile();
        }
    }

    /// <summary>Downloads the account's avatar; null when the URL is empty or the fetch fails.</summary>
    public async Task<byte[]?> FetchAvatarAsync(string url, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)) return null;
        try
        {
            using var response = await Http.GetAsync(uri, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            byte[] bytes = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            return bytes.Length is > 0 and <= 2 * 1024 * 1024 ? bytes : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
        {
            AppLog.Warn("Sign-in: the account avatar could not be downloaded.", ex);
            return null;
        }
    }

    private static string? MessageOf(string json)
    {
        try
        {
            if (JsonNode.Parse(json) is not JsonObject root) return null;
            foreach (string key in new[] { "message", "error", "errorMessage", "msg", "detail" })
            {
                string value = StringOf(root, key);
                if (value.Length > 0) return value;
            }
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string StringOf(JsonObject? root, string name) =>
        root?[name] is JsonValue value && value.TryGetValue<string>(out var text) ? (text ?? "").Trim() : "";
}
