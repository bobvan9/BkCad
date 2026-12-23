// Account-level translation entitlement and the engine catalog returned by
// GET /Translate/Get/Engines. The server is the only source of selectable
// engines: HTTP 403 translate_disabled/forbidden means the signed-in account
// has no translation service; HTTP 200 means the engines marked available are
// the only ones the client may offer.

using System.Net.Http;
using BkCad.App.Roam;
using BkCad.Editor;

namespace BkCad.App.Translate;

internal enum TranslateAccessState
{
    Unknown,
    Enabled,
    Disabled,
}

internal sealed record TranslateAccessResult(
    TranslateAccessState State, string Message, TranslateEnginesPayload? Payload);

internal static class TranslateAccess
{
    private const string DisabledMessageKey =
        "This account has not enabled the translation service. Contact your administrator to enable it in Translation service management.";

    private const string VerifyFailedKey =
        "Could not verify the translation service. Check the network connection and try again.";

    private static readonly object Gate = new();
    private static TranslateAccessState _state = TranslateAccessState.Unknown;
    private static TranslateEnginesPayload? _payload;
    private static string _message = "";
    private static long _generation;

    /// <summary>Startup, background refreshes and online-window metadata all share this timeout.</summary>
    public static TimeSpan RequestTimeout { get; } = TimeSpan.FromSeconds(8);

    /// <summary>Raised on a background or UI thread whenever the access state changes.</summary>
    public static event Action? Changed;

    /// <summary>Overridable client for tests; production uses the shared ERP client.</summary>
    internal static Func<ErpTranslateClient> ClientFactory { get; set; } = () => ErpTranslateClient.Shared;

    public static TranslateAccessState State
    {
        get { lock (Gate) return _state; }
    }

    /// <summary>True only once the server has explicitly refused the account.</summary>
    public static bool IsBlocked => State == TranslateAccessState.Disabled;

    /// <summary>Unknown (not checked yet or network failure) keeps the saved switches usable.</summary>
    public static bool IsAllowed => State != TranslateAccessState.Disabled;

    public static string DisabledMessage =>
        Loc.T(DisabledMessageKey);

    public static TranslateEnginesPayload? Payload
    {
        get { lock (Gate) return _state == TranslateAccessState.Enabled ? _payload : null; }
    }

    /// <summary>The engines the server currently allows this account to use.</summary>
    public static IReadOnlyList<TranslateEngineInfo> AvailableEngines
    {
        get
        {
            lock (Gate)
            {
                if (_state != TranslateAccessState.Enabled || _payload == null)
                    return Array.Empty<TranslateEngineInfo>();
                return AvailableFrom(_payload);
            }
        }
    }

    /// <summary>Checks the account with the translation API and caches its engine metadata.</summary>
    public static async Task<TranslateAccessResult> RefreshAsync(
        ErpTranslateClient? client = null, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        var generation = Interlocked.Read(ref _generation);
        var outcome = await FetchAsync(client ?? ClientFactory(), timeout ?? RequestTimeout, ct).ConfigureAwait(false);
        return ApplyOutcome(outcome, generation);
    }

    /// <summary>Blocking variant for a user click in Options; safe on the UI thread because the
    /// network continuation never touches UI state and the outcome is applied back on this thread.</summary>
    public static TranslateAccessResult RefreshSync(
        ErpTranslateClient? client = null, TimeSpan? timeout = null)
    {
        var generation = Interlocked.Read(ref _generation);
        var outcome = FetchAsync(client ?? ClientFactory(), timeout ?? RequestTimeout, CancellationToken.None)
            .GetAwaiter().GetResult();
        return ApplyOutcome(outcome, generation);
    }

    /// <summary>Adopts a payload the caller already fetched (for example from a test client).</summary>
    public static void Adopt(TranslateEnginesPayload payload)
    {
        Interlocked.Increment(ref _generation);
        var changed = false;
        lock (Gate)
        {
            changed = _state != TranslateAccessState.Enabled || _payload != payload;
            _state = TranslateAccessState.Enabled;
            _payload = payload;
            _message = "";
        }
        if (changed) RaiseChanged();
    }

    /// <summary>Forgets the cached account status (session changed or tests).</summary>
    public static void Reset()
    {
        Interlocked.Increment(ref _generation);
        var changed = false;
        lock (Gate)
        {
            changed = _state != TranslateAccessState.Unknown || _payload != null || _message.Length > 0;
            _state = TranslateAccessState.Unknown;
            _payload = null;
            _message = "";
        }
        if (changed) RaiseChanged();
    }

    /// <summary>Records an API error from a translation call; disable everything when the account is refused.</summary>
    public static void NoteException(TranslateApiException ex)
    {
        if (!IsAccountRefused(ex)) return;
        MarkDisabled(DisabledText(ex));
    }

    /// <summary>Empty when the account may use the shared translation/dimension service, otherwise
    /// the refusal message. A cached refusal is re-checked with the server first so an account
    /// enabled in the backend works without restarting the app.</summary>
    public static async Task<string> RefusalMessageAsync()
    {
        if (!IsBlocked) return "";
        var refreshed = await RefreshAsync();
        if (!IsBlocked) return "";
        return refreshed.Message.Length > 0 ? refreshed.Message : DisabledMessage;
    }

    /// <summary>Picks the saved engine when granted, otherwise the server default or first granted engine.</summary>
    public static string ResolveEngine(string? preferred, TranslateEnginesPayload? payload = null)
    {
        var source = payload ?? Payload;
        var available = source == null ? Array.Empty<TranslateEngineInfo>() : AvailableFrom(source);
        var normalized = NormalizeEngineId(preferred);
        if (available.Count == 0) return normalized;
        if (normalized.Length > 0 && available.Any(e => string.Equals(e.Id, normalized, StringComparison.OrdinalIgnoreCase)))
            return available.First(e => string.Equals(e.Id, normalized, StringComparison.OrdinalIgnoreCase)).Id;
        var fallback = NormalizeEngineId(source?.Default);
        if (fallback.Length > 0 && available.Any(e => string.Equals(e.Id, fallback, StringComparison.OrdinalIgnoreCase)))
            return available.First(e => string.Equals(e.Id, fallback, StringComparison.OrdinalIgnoreCase)).Id;
        return available[0].Id;
    }

    public static string NormalizeEngineId(string? engine) =>
        string.IsNullOrWhiteSpace(engine) ? "" : engine.Trim().ToLowerInvariant();

    private static IReadOnlyList<TranslateEngineInfo> AvailableFrom(TranslateEnginesPayload payload)
    {
        var list = new List<TranslateEngineInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var info in payload.Engines)
        {
            if (!info.Available) continue;
            var id = NormalizeEngineId(info.Id);
            if (id.Length == 0 || !seen.Add(id)) continue;
            list.Add(info with { Id = id });
        }
        return list;
    }

    private sealed record FetchOutcome(TranslateAccessState State, TranslateEnginesPayload? Payload, string Message);

    private static async Task<FetchOutcome> FetchAsync(ErpTranslateClient client, TimeSpan timeout, CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(timeout);
        try
        {
            var payload = await client.GetEnginesAsync(linked.Token).ConfigureAwait(false);
            return new FetchOutcome(TranslateAccessState.Enabled, payload, "");
        }
        catch (TranslateApiException ex) when (IsAccountRefused(ex))
        {
            return new FetchOutcome(TranslateAccessState.Disabled, null, DisabledText(ex));
        }
        catch (TranslateApiException ex) when (string.Equals(ex.Code, "timeout", StringComparison.OrdinalIgnoreCase))
        {
            return new FetchOutcome(TranslateAccessState.Unknown, null, Loc.T(VerifyFailedKey));
        }
        catch (TranslateApiException ex)
        {
            return new FetchOutcome(TranslateAccessState.Unknown, null, ex.Message);
        }
        catch (OperationCanceledException)
        {
            return new FetchOutcome(TranslateAccessState.Unknown, null, Loc.T(VerifyFailedKey));
        }
        catch (HttpRequestException)
        {
            return new FetchOutcome(TranslateAccessState.Unknown, null, Loc.T(VerifyFailedKey));
        }
        catch (Exception ex)
        {
            AppLog.Warn("Translate: access check failed.", ex);
            return new FetchOutcome(TranslateAccessState.Unknown, null, Loc.T(VerifyFailedKey));
        }
    }

    private static TranslateAccessResult ApplyOutcome(FetchOutcome outcome, long generation)
    {
        var changed = false;
        TranslateAccessState state;
        string message;
        TranslateEnginesPayload? payload;
        lock (Gate)
        {
            if (generation != Interlocked.Read(ref _generation))
            {
                // The session changed while the request was in flight; drop the stale answer.
                return new TranslateAccessResult(_state, _message.Length > 0 ? _message : Loc.T(VerifyFailedKey), _payload);
            }
            if (outcome.State == TranslateAccessState.Unknown)
            {
                // Do not erase a known state on a transient failure; report the failure to the caller.
                return new TranslateAccessResult(TranslateAccessState.Unknown, outcome.Message, null);
            }
            if (outcome.State == TranslateAccessState.Enabled)
            {
                changed = _state != TranslateAccessState.Enabled || _payload != outcome.Payload || _message.Length > 0;
                _state = TranslateAccessState.Enabled;
                _payload = outcome.Payload;
                _message = "";
            }
            else
            {
                changed = _state != TranslateAccessState.Disabled || _message != outcome.Message || _payload != null;
                _state = TranslateAccessState.Disabled;
                _payload = null;
                _message = outcome.Message;
            }
            state = _state;
            message = outcome.State == TranslateAccessState.Disabled ? _message : "";
            payload = _payload;
        }
        if (changed) RaiseChanged();
        return new TranslateAccessResult(state, message, payload);
    }

    private static void MarkDisabled(string message)
    {
        Interlocked.Increment(ref _generation);
        var changed = false;
        lock (Gate)
        {
            changed = _state != TranslateAccessState.Disabled || _message != message || _payload != null;
            _state = TranslateAccessState.Disabled;
            _payload = null;
            _message = message;
        }
        if (changed) RaiseChanged();
    }

    private static bool IsAccountRefused(TranslateApiException ex) =>
        string.Equals(ex.Code, "translate_disabled", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(ex.Code, "forbidden", StringComparison.OrdinalIgnoreCase);

    private static string DisabledText(TranslateApiException ex)
    {
        if (string.Equals(ex.Code, "translate_disabled", StringComparison.OrdinalIgnoreCase))
            return Loc.IsZh && ex.Message.Length > 0 ? ex.Message : Loc.T(DisabledMessageKey);
        return ex.Message.Length > 0 ? ex.Message : Loc.T(DisabledMessageKey);
    }

    private static void RaiseChanged()
    {
        try
        {
            Changed?.Invoke();
        }
        catch (Exception ex)
        {
            AppLog.Warn("Translate: access change handler failed.", ex);
        }
    }
}
