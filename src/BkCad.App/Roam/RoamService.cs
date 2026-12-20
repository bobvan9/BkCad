// Roaming service: keeps this PC's roamable configuration in step with the
// signed-in ERP account's cloud copy. The session comes from the EPX workspace
// (the ERP web app reports it only when "remember me" was chosen). Local edits
// are pushed after a short debounce; on sign-in, startup and manual sync the
// two sides are compared through the last-synced server revision and payload
// hash so whichever side changed wins (a first link pulls an existing cloud
// copy, otherwise the local configuration seeds the cloud).

using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BkCad.App.Mail;

namespace BkCad.App.Roam;

internal enum RoamManualResult
{
    Ok,
    NotConnected,
    NoCloudConfig,
    Failed,
}

internal sealed class RoamService
{
    public static RoamService Shared { get; } = new();

    private static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(8);
    private const int DebounceMs = 1500;

    private readonly RoamClient _client;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _stateLock = new();
    private readonly System.Threading.Timer _debounce;
    private RoamState _state;
    private volatile bool _applying;

    /// <summary>Raised on a worker thread after a cloud configuration was written locally.</summary>
    public event Action<RoamApplyResult>? Applied;

    /// <summary>Raised on a worker thread when the linked ERP session starts (true) or stops (false).</summary>
    public event Action<bool, string>? SessionChanged;

    internal RoamService() : this(new RoamClient(SharedHttpClient(), RoamClient.DefaultBaseUrl))
    {
    }

    internal RoamService(RoamClient client)
    {
        _client = client;
        _state = RoamStateStore.Load();
        _debounce = new System.Threading.Timer(_ => _ = SyncDebouncedAsync());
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

    /// <summary>Called when the ERP page reports a remembered session (username + access token).</summary>
    public async Task HandleErpSessionAsync(string username, string accessToken, CancellationToken ct = default)
    {
        username = (username ?? "").Trim().ToLowerInvariant();
        accessToken = (accessToken ?? "").Trim();
        if (!IsValidUsername(username) || !IsValidToken(accessToken)) return;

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
            bool newAccount;
            lock (_stateLock)
            {
                newAccount = !string.Equals(_state.Username, username, StringComparison.OrdinalIgnoreCase);
                if (newAccount)
                {
                    _state = new RoamState { Username = username, Token = accessToken };
                }
                else
                {
                    _state.Token = accessToken;
                }
                RoamStateStore.Save(_state);
            }
            Raise(() => SessionChanged?.Invoke(true, username));
            await SyncLockedAsync(firstLink: newAccount, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Keep the session; the next change or startup sync retries.
            AppLog.Warn("Roam: sync after sign-in failed.", ex);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Called when the ERP page no longer has a remembered session (logout or unremembered sign-in).</summary>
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
            RoamStateStore.Save(_state);
        }
        Raise(() => SessionChanged?.Invoke(false, username));
        return Task.CompletedTask;
    }

    // Sync triggers ----------------------------------------------------------

    /// <summary>Called after a roamable local file is saved; schedules a debounced push.</summary>
    public void NotifyLocalChanged()
    {
        if (_applying) return;
        lock (_stateLock)
        {
            if (_state.Username.Length == 0 || _state.Token.Length == 0) return;
        }
        try { _debounce.Change(DebounceMs, Timeout.Infinite); }
        catch (ObjectDisposedException) { }
    }

    /// <summary>Runs one sync against the cloud; true when the cloud or local files changed.</summary>
    public async Task<bool> SyncNowAsync(CancellationToken ct = default)
    {
        try
        {
            if (!await _gate.WaitAsync(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false)) return false;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        try
        {
            bool connected;
            lock (_stateLock) connected = _state.Username.Length > 0 && _state.Token.Length > 0;
            if (!connected) return false;
            return await SyncLockedAsync(firstLink: false, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Roam: sync failed.", ex);
            return false;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Startup sync before any window exists (blocking, short timeout, no UI callbacks needed).</summary>
    public void StartupSync()
    {
        bool connected;
        lock (_stateLock) connected = _state.Username.Length > 0 && _state.Token.Length > 0;
        if (!connected) return;
        try
        {
            if (!_gate.Wait(TimeSpan.FromSeconds(1))) return;
        }
        catch (ObjectDisposedException)
        {
            return;
        }
        try
        {
            using var cts = new CancellationTokenSource(StartupTimeout);
            SyncLockedAsync(firstLink: false, cts.Token).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            AppLog.Warn("Roam: startup sync failed; the app continues offline.", ex);
        }
        finally
        {
            _gate.Release();
        }
    }

    private Task SyncDebouncedAsync() => SyncNowAsync();

    // Manual actions (ERP Tools menu) -----------------------------------------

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

    // Sync core (caller holds _gate) -----------------------------------------

    private async Task<bool> SyncLockedAsync(bool firstLink, CancellationToken ct)
    {
        var state = Snapshot();
        if (state.Username.Length == 0 || state.Token.Length == 0) return false;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(RequestTimeout);
        var token = timeout.Token;
        try
        {
            var local = RoamPayload.Build();
            var localHash = RoamPayload.Hash(local);
            var remote = await WithAuthAsync(state, t => _client.GetAsync(t, token), token).ConfigureAwait(false);

            if (remote == null)
                return await PushLockedAsync(state, local, localHash, token).ConfigureAwait(false);

            var linkPending = firstLink || state.ServerUpdatedAt.Length == 0;
            if (linkPending)
                return await PullLockedAsync(state, remote).ConfigureAwait(false);

            if (!string.Equals(remote.UpdatedAt, state.ServerUpdatedAt, StringComparison.Ordinal))
            {
                if (string.Equals(localHash, state.LastHash, StringComparison.OrdinalIgnoreCase))
                    return await PullLockedAsync(state, remote).ConfigureAwait(false);
                // Both sides changed: keep this PC's edits and overwrite the cloud copy.
                return await PushLockedAsync(state, local, localHash, token).ConfigureAwait(false);
            }

            if (!string.Equals(localHash, state.LastHash, StringComparison.OrdinalIgnoreCase))
                return await PushLockedAsync(state, local, localHash, token).ConfigureAwait(false);

            if (state.LastHash.Length == 0) UpdateState(state.Username, s => s.LastHash = localHash);
            return false;
        }
        catch (RoamUnauthorizedException ex)
        {
            AppLog.Warn("Roam: session expired during sync.", ex);
            ClearExpired();
            return false;
        }
        catch (Exception ex) when (IsTransient(ex))
        {
            AppLog.Warn("Roam: sync request failed.", ex);
            return false;
        }
    }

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
                RoamStateStore.Save(_state);
                saved = true;
            }
        }
        return saved;
    }

    private Task<bool> PullLockedAsync(RoamState state, RoamRemote remote)
    {
        _applying = true;
        try
        {
            var applied = RoamPayload.Apply(remote.Config);
            if (applied.Failed)
            {
                // Some groups could not be written: keep the cloud watermark where it was so the next sync retries.
                AppLog.Error("Roam: cloud configuration was only partially applied; the sync watermark was not advanced.");
                Raise(() => Applied?.Invoke(applied));
                return Task.FromResult(false);
            }
            string newHash;
            try { newHash = RoamPayload.Hash(RoamPayload.Build()); }
            catch (Exception ex)
            {
                AppLog.Warn("Roam: local payload could not be rebuilt after pull; remote hash used.", ex);
                newHash = RoamPayload.Hash(remote.Config);
            }
            lock (_stateLock)
            {
                if (string.Equals(_state.Username, state.Username, StringComparison.OrdinalIgnoreCase))
                {
                    _state.ServerUpdatedAt = remote.UpdatedAt;
                    _state.LastHash = newHash;
                    RoamStateStore.Save(_state);
                }
            }
            // Keep the guard up while the UI applies the result so the UI's own saves are not pushed back.
            Raise(() => Applied?.Invoke(applied));
            return Task.FromResult(true);
        }
        finally
        {
            _applying = false;
        }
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
            RoamStateStore.Save(_state);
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
            RoamStateStore.Save(_state);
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
