// Roaming service: keeps the signed-in ERP account's session and uploads or
// downloads the cloud configuration only when asked to (the manual upload and
// download actions). Nothing is pushed or pulled automatically: signing in,
// starting the app and editing local settings never touch the cloud copy.
// The session comes from the ERP workspace. "Remember me" sessions are saved to
// disk; sessions without it stay in memory for the lifetime of this process and
// are used to restore the ERP page's desktop session while the app is running.
// Signing out clears this PC first and then asks the API to drop the token.

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BkCad.App.Account;
using BkCad.App.Mail;

namespace BkCad.App.Roam;

internal enum RoamManualResult
{
    Ok,
    NotConnected,
    NoCloudConfig,
    Failed,
}

internal sealed record RoamHostSession(string Username, string AccessToken, bool Remember, string ProfileJson);

internal sealed class RoamService
{
    public static RoamService Shared { get; } = new();

    private const int MaxProfileJsonLength = 65536;

    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(8);

    /// <summary>How long a sign-out waits for the API to drop the token before giving up.</summary>
    private static readonly TimeSpan RevokeTimeout = TimeSpan.FromSeconds(5);

    private readonly RoamClient _client;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _stateLock = new();
    private RoamState _state;
    private bool _remember;
    private string _profileJson = "";

    /// <summary>Raised on a worker thread after a cloud configuration was written locally.</summary>
    public event Action<RoamApplyResult>? Applied;

    /// <summary>Raised on a worker thread when the linked ERP session starts (true) or stops (false).</summary>
    public event Action<bool, string>? SessionChanged;

    /// <summary>Raised on a worker thread when the ERP reported a new display name or avatar link.</summary>
    public event Action? ProfileChanged;

    internal RoamService() : this(new RoamClient(SharedHttpClient(), RoamClient.DefaultBaseUrl))
    {
    }

    internal RoamService(RoamClient client)
    {
        _client = client;
        _state = RoamStateStore.Load();
        _remember = _state.Username.Length > 0 && _state.Token.Length > 0;
    }

    internal bool RememberMe
    {
        get { lock (_stateLock) return _remember; }
    }

    internal void SetSessionForTests(string username, string accessToken, bool remember = false, string profileJson = "")
    {
        lock (_stateLock)
        {
            _state = new RoamState { Username = username, Token = accessToken };
            _remember = remember;
            _profileJson = NormalizeProfile(profileJson);
        }
    }

    internal void ClearSessionForTests()
    {
        lock (_stateLock)
        {
            _state = new RoamState();
            _remember = false;
            _profileJson = "";
        }
    }

    internal RoamHostSession? HostSession()
    {
        lock (_stateLock)
        {
            if (_state.Username.Length == 0 || _state.Token.Length == 0) return null;
            return new RoamHostSession(_state.Username, _state.Token, _remember, _profileJson);
        }
    }

    /// <summary>Adopts the session handed over by the foreground app over the local service pipe.</summary>
    internal void ApplyHostSession(string username, string accessToken, bool remember = true, string? profileJson = null)
    {
        username = (username ?? "").Trim().ToLowerInvariant();
        accessToken = (accessToken ?? "").Trim();
        if (!IsValidUsername(username) || !IsValidToken(accessToken))
        {
            ClearHostSession();
            return;
        }
        var profile = NormalizeProfile(profileJson);
        lock (_stateLock)
        {
            if (!string.Equals(_state.Username, username, StringComparison.OrdinalIgnoreCase))
                _state = new RoamState { Username = username, Token = accessToken };
            else
                _state.Token = accessToken;
            _remember = remember;
            _profileJson = profile;
        }
        Raise(() => SessionChanged?.Invoke(true, username));
    }

    internal void ClearHostSession()
    {
        string username;
        bool wasConnected;
        lock (_stateLock)
        {
            wasConnected = _state.Username.Length > 0 && _state.Token.Length > 0;
            username = _state.Username;
            if (!wasConnected)
            {
                _remember = false;
                _profileJson = "";
                return;
            }
            _state.Token = "";
            _profileJson = "";
            _remember = false;
        }
        Raise(() => SessionChanged?.Invoke(false, username));
    }

    private static HttpClient SharedHttpClient() => new(new SocketsHttpHandler
    {
        ConnectTimeout = TimeSpan.FromSeconds(4),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    })
    {
        Timeout = TimeSpan.FromSeconds(10),
    };

    public bool Connected
    {
        get { lock (_stateLock) return _state.Username.Length > 0 && _state.Token.Length > 0; }
    }

    public string Username
    {
        get { lock (_stateLock) return _state.Username; }
    }

    /// <summary>What the title bar shows: the ERP display name, else the account name.</summary>
    public string DisplayName
    {
        get
        {
            lock (_stateLock)
                return _state.DisplayName.Length > 0 ? _state.DisplayName : _state.Username;
        }
    }

    public string AvatarUrl
    {
        get { lock (_stateLock) return _state.AvatarUrl; }
    }

    /// <summary>
    /// Signs in with the ERP account: the password is verified by the ERP API, and
    /// the session it returns stays here. The ERP workspace takes the session from
    /// BkCad, so the app - not the web page - decides who is signed in.
    /// </summary>
    public async Task<SignInResult> SignInAsync(string username, string password, bool remember = true,
        CancellationToken ct = default)
    {
        var result = await ErpAuthClient.Shared.LoginAsync(username, password, ct).ConfigureAwait(false);
        if (!result.Ok) return result;
        string account = result.Username;
        if (!IsValidUsername(account) || !IsValidToken(result.AccessToken))
            return SignInResult.Failure("The ERP server returned a session BkCad cannot use.");
        lock (_stateLock)
        {
            _state = new RoamState
            {
                Username = account,
                Token = result.AccessToken,
                DisplayName = result.DisplayName,
                AvatarUrl = result.AvatarUrl,
            };
            _remember = remember;
            _profileJson = "";
            if (remember) RoamStateStore.Save(_state);
            else RoamStateStore.Clear();
        }
        Raise(() => SessionChanged?.Invoke(true, account));
        return result;
    }

    /// <summary>
    /// Refreshes the name and the avatar link the title bar shows. The login reply carries a
    /// signed, short-lived avatar URL: a session restored from disk keeps an expired one, the
    /// download then fails and the account picture silently falls back to the initial. Asking the
    /// ERP again (GET /User/Get/Me) brings back a fresh link. Failures change nothing, so an
    /// offline start keeps the saved values.
    /// </summary>
    public async Task RefreshProfileAsync(CancellationToken ct = default)
    {
        string token;
        lock (_stateLock) token = _state.Token;
        if (token.Length == 0) return;

        ErpProfile profile;
        try
        {
            profile = await ErpAuthClient.Shared.MeAsync(token, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Roam: the account profile could not be refreshed.", ex);
            return;
        }
        if (!profile.Ok) return;

        bool changed = false;
        lock (_stateLock)
        {
            // A sign-out (or another account) may have replaced the session while we were waiting.
            if (!string.Equals(_state.Token, token, StringComparison.Ordinal)) return;
            if (profile.DisplayName.Length > 0 &&
                !string.Equals(_state.DisplayName, profile.DisplayName, StringComparison.Ordinal))
            {
                _state.DisplayName = profile.DisplayName;
                changed = true;
            }
            if (profile.AvatarUrl.Length > 0 &&
                !string.Equals(_state.AvatarUrl, profile.AvatarUrl, StringComparison.Ordinal))
            {
                _state.AvatarUrl = profile.AvatarUrl;
                changed = true;
            }
            if (changed && _remember) RoamStateStore.Save(_state);
        }
        if (changed) Raise(() => ProfileChanged?.Invoke());
    }

    /// <summary>
    /// Drops the account session and the saved token, then revokes the token at the ERP
    /// API in the background. The local session is cleared first so signing out never
    /// waits for the network.
    /// </summary>
    public void SignOut() => _ = SignOutAsync();

    /// <summary>
    /// Signs out: clears the local session and the saved token immediately, then tells
    /// the server to drop the token (POST /User/Post/Logout). A server that cannot be
    /// reached does not keep this PC signed in - the local token is gone either way.
    /// </summary>
    public async Task SignOutAsync(CancellationToken ct = default)
    {
        string token;
        lock (_stateLock) token = _state.Token;
        ClearHostSession();
        // An explicit sign-out forgets the account entirely (an expired session only drops the token).
        lock (_stateLock)
        {
            _state = new RoamState();
            _profileJson = "";
        }
        RoamStateStore.Clear();
        if (token.Length == 0) return;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(RevokeTimeout);
            if (!await _client.LogoutAsync(token, timeout.Token).ConfigureAwait(false))
                AppLog.Warn("Roam: the ERP server did not accept the sign-out; the local session was cleared anyway.");
            else
                AppLog.Info("Roam: signed out and the ERP token was revoked.");
        }
        catch (Exception ex) when (IsTransient(ex))
        {
            AppLog.Warn("Roam: could not reach the ERP server to revoke the token; the local session was cleared anyway.", ex);
        }
    }

    /// <summary>The signed-in account's current ERP access token, or null when no session is linked.</summary>
    public string? AccessToken
    {
        get
        {
            lock (_stateLock)
                return _state.Username.Length > 0 && _state.Token.Length > 0 ? _state.Token : null;
        }
    }

    /// <summary>
    /// Exchanges a token the API rejected (401) for a fresh one through the ERP refresh
    /// endpoint. Returns the token now in use (a newer one when another caller already
    /// renewed it), or null when there is no session or the server refused the renewal
    /// (the linked session is cleared, as in roaming). Network failures propagate.
    /// </summary>
    public async Task<string?> RenewAccessTokenAsync(string rejectedToken, CancellationToken ct = default)
    {
        if (!await _gate.WaitAsync(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false))
            return AccessToken;
        try
        {
            string user;
            string token;
            lock (_stateLock)
            {
                user = _state.Username;
                token = _state.Token;
            }
            if (user.Length == 0 || token.Length == 0) return null;
            if (!string.Equals(token, rejectedToken, StringComparison.Ordinal)) return token;

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(RequestTimeout);
            var refreshed = await _client.RefreshAsync(token, timeout.Token).ConfigureAwait(false);
            if (refreshed == null || !IsValidToken(refreshed.AccessToken))
            {
                ClearExpired();
                return null;
            }
            if (refreshed.Username.Length > 0 &&
                !string.Equals(refreshed.Username, user, StringComparison.OrdinalIgnoreCase))
            {
                ClearExpired();
                return null;
            }
            UpdateState(user, s => s.Token = refreshed.AccessToken);
            return refreshed.AccessToken;
        }
        finally
        {
            _gate.Release();
        }
    }

    // ERP session ------------------------------------------------------------

    /// <summary>Called when the ERP page reports a signed-in session (username + access token).</summary>
    public async Task HandleErpSessionAsync(string username, string accessToken, bool remember = true,
        string? profileJson = null, CancellationToken ct = default)
    {
        username = (username ?? "").Trim().ToLowerInvariant();
        accessToken = (accessToken ?? "").Trim();
        if (!IsValidUsername(username) || !IsValidToken(accessToken)) return;
        var profile = NormalizeProfile(profileJson);

        try
        {
            if (!await _gate.WaitAsync(TimeSpan.FromSeconds(30), ct).ConfigureAwait(false)) return;
        }
        catch (OperationCanceledException)
        {
            return;
        }
        try
        {
            bool changed;
            lock (_stateLock)
            {
                var sameAccount = string.Equals(_state.Username, username, StringComparison.OrdinalIgnoreCase);
                changed = !sameAccount ||
                          !string.Equals(_state.Token, accessToken, StringComparison.Ordinal) ||
                          _remember != remember ||
                          !string.Equals(_profileJson, profile, StringComparison.Ordinal);
                if (!sameAccount) _state = new RoamState { Username = username, Token = accessToken };
                else _state.Token = accessToken;
                _remember = remember;
                _profileJson = profile;
                if (remember) RoamStateStore.Save(_state);
                else RoamStateStore.Clear();
            }
            // The ERP page repeats the handshake on every load, so an identical session is not
            // news: raising it again would reload the workspace and send the UI round the same
            // page again and again (that is the flashing ERP panel).
            if (changed) Raise(() => SessionChanged?.Invoke(true, username));
        }
        catch (Exception ex)
        {
            AppLog.Warn("Roam: could not store the ERP session.", ex);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Called when the ERP page no longer has a session (logout or expiry).</summary>
    public Task HandleErpSessionClearedAsync()
    {
        string username = "";
        bool wasConnected;
        lock (_stateLock)
        {
            wasConnected = _state.Username.Length > 0 && _state.Token.Length > 0;
            username = _state.Username;
            if (!wasConnected) return Task.CompletedTask;
            _state.Token = "";
            _profileJson = "";
            if (_remember) RoamStateStore.Save(_state);
            else RoamStateStore.Clear();
            _remember = false;
        }
        Raise(() => SessionChanged?.Invoke(false, username));
        return Task.CompletedTask;
    }

    // Manual actions ---------------------------------------------------------

    /// <summary>Overwrites the cloud copy with this PC's configuration.</summary>
    public async Task<RoamManualResult> UploadNowAsync(CancellationToken ct = default)
    {
        try
        {
            if (!await _gate.WaitAsync(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false)) return RoamManualResult.Failed;
        }
        catch (OperationCanceledException)
        {
            return RoamManualResult.Failed;
        }
        try
        {
            var state = Snapshot();
            if (state.Username.Length == 0 || state.Token.Length == 0) return RoamManualResult.NotConnected;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(RequestTimeout);
            var local = RoamPayload.Build();
            var hash = RoamPayload.Hash(local);
            return await PushLockedAsync(state, local, hash, timeout.Token).ConfigureAwait(false)
                ? RoamManualResult.Ok
                : RoamManualResult.Failed;
        }
        catch (RoamUnauthorizedException ex)
        {
            AppLog.Warn("Roam: upload rejected because the session expired.", ex);
            ClearExpired();
            return RoamManualResult.Failed;
        }
        catch (Exception ex) when (IsTransient(ex))
        {
            AppLog.Warn("Roam: upload failed.", ex);
            return RoamManualResult.Failed;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Replaces this PC's configuration with the cloud copy.</summary>
    public async Task<RoamManualResult> DownloadNowAsync(CancellationToken ct = default)
    {
        try
        {
            if (!await _gate.WaitAsync(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false)) return RoamManualResult.Failed;
        }
        catch (OperationCanceledException)
        {
            return RoamManualResult.Failed;
        }
        try
        {
            var state = Snapshot();
            if (state.Username.Length == 0 || state.Token.Length == 0) return RoamManualResult.NotConnected;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(RequestTimeout);
            var remote = await WithAuthAsync(state, token => _client.GetAsync(token, timeout.Token), timeout.Token).ConfigureAwait(false);
            if (remote == null) return RoamManualResult.NoCloudConfig;
            return await PullLockedAsync(state, remote).ConfigureAwait(false)
                ? RoamManualResult.Ok
                : RoamManualResult.Failed;
        }
        catch (RoamUnauthorizedException ex)
        {
            AppLog.Warn("Roam: download rejected because the session expired.", ex);
            ClearExpired();
            return RoamManualResult.Failed;
        }
        catch (Exception ex) when (IsTransient(ex))
        {
            AppLog.Warn("Roam: download failed.", ex);
            return RoamManualResult.Failed;
        }
        finally
        {
            _gate.Release();
        }
    }

    // Transfer core (caller holds _gate) -------------------------------------

    private async Task<T> WithAuthAsync<T>(RoamState state, Func<string, Task<T>> call, CancellationToken ct)
    {
        try
        {
            return await call(state.Token).ConfigureAwait(false);
        }
        catch (RoamUnauthorizedException)
        {
            var refreshed = await _client.RefreshAsync(state.Token, ct).ConfigureAwait(false);
            if (refreshed == null || !IsValidToken(refreshed.AccessToken)) throw;
            if (refreshed.Username.Length > 0 && !string.Equals(refreshed.Username, state.Username, StringComparison.OrdinalIgnoreCase))
                throw;
            state.Token = refreshed.AccessToken;
            UpdateState(state.Username, s => s.Token = refreshed.AccessToken);
            return await call(state.Token).ConfigureAwait(false);
        }
    }

    private async Task<bool> PushLockedAsync(RoamState state, JsonObject local, string localHash, CancellationToken ct)
    {
        var updatedAt = await WithAuthAsync(state, t => _client.SaveAsync(t, local, ct), ct).ConfigureAwait(false);
        var saved = false;
        lock (_stateLock)
        {
            if (string.Equals(_state.Username, state.Username, StringComparison.OrdinalIgnoreCase))
            {
                _state.ServerUpdatedAt = updatedAt;
                _state.LastHash = localHash;
                if (_remember) RoamStateStore.Save(_state);
                saved = true;
            }
        }
        return saved;
    }

    private Task<bool> PullLockedAsync(RoamState state, RoamRemote remote)
    {
        var applied = RoamPayload.Apply(remote.Config);
        if (applied.Failed)
        {
            // Some groups could not be written: keep the cloud watermark where it was so a later download retries.
            AppLog.Error("Roam: cloud configuration was only partially applied; the cloud watermark was not advanced.");
            Raise(() => Applied?.Invoke(applied));
            return Task.FromResult(false);
        }
        string newHash;
        try { newHash = RoamPayload.Hash(RoamPayload.Build()); }
        catch (Exception ex)
        {
            AppLog.Warn("Roam: local payload could not be rebuilt after download; remote hash used.", ex);
            newHash = RoamPayload.Hash(remote.Config);
        }
        lock (_stateLock)
        {
            if (string.Equals(_state.Username, state.Username, StringComparison.OrdinalIgnoreCase))
            {
                _state.ServerUpdatedAt = remote.UpdatedAt;
                _state.LastHash = newHash;
                if (_remember) RoamStateStore.Save(_state);
            }
        }
        Raise(() => Applied?.Invoke(applied));
        return Task.FromResult(true);
    }

    private void ClearExpired()
    {
        string username;
        bool wasConnected;
        lock (_stateLock)
        {
            wasConnected = _state.Username.Length > 0 && _state.Token.Length > 0;
            username = _state.Username;
            if (!wasConnected) return;
            _state.Token = "";
            _profileJson = "";
            if (_remember) RoamStateStore.Save(_state);
            else RoamStateStore.Clear();
            _remember = false;
        }
        Raise(() => SessionChanged?.Invoke(false, username));
    }

    // Helpers ----------------------------------------------------------------

    private RoamState Snapshot()
    {
        lock (_stateLock)
        {
            return new RoamState
            {
                Username = _state.Username,
                Token = _state.Token,
                ServerUpdatedAt = _state.ServerUpdatedAt,
                LastHash = _state.LastHash,
            };
        }
    }

    private void UpdateState(string username, Action<RoamState> change)
    {
        lock (_stateLock)
        {
            if (!string.Equals(_state.Username, username, StringComparison.OrdinalIgnoreCase)) return;
            change(_state);
            if (_remember) RoamStateStore.Save(_state);
        }
    }

    private static string NormalizeProfile(string? profileJson)
    {
        if (string.IsNullOrWhiteSpace(profileJson)) return "";
        if (profileJson.Length > MaxProfileJsonLength) return "";
        try
        {
            using var doc = JsonDocument.Parse(profileJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return "";
            return doc.RootElement.GetRawText();
        }
        catch (JsonException)
        {
            return "";
        }
    }

    private static void Raise(Action action)
    {
        try { action(); }
        catch (Exception ex)
        {
            AppLog.Error("Roam: a configuration-change handler failed.", ex);
        }
    }

    private static bool IsTransient(Exception ex) =>
        ex is HttpRequestException or OperationCanceledException or IOException or JsonException
            or InvalidOperationException or FormatException or MailAccountStoreException;

    internal static bool IsValidUsername(string username) =>
        Regex.IsMatch(username, "^[a-z0-9][a-z0-9_.-]{0,63}$");

    internal static bool IsValidToken(string token)
    {
        if (token.Length is <= 20 or > 8192) return false;
        if (token.Any(char.IsWhiteSpace)) return false;
        var dots = 0;
        foreach (var c in token) if (c == '.') dots++;
        return dots == 2;
    }
}
