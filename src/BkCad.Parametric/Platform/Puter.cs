// Ported from reference/everything/src/parametric/src/platform/puter.ts (AGPL-3.0-only).
// Every Puter SDK call goes through this module so the app works the same
// with or without Puter (signed out, offline, or in tests).

using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BkCad.Parametric.App;

namespace BkCad.Parametric.Platform;

public sealed class PuterFSItem
{
    public string? Id { get; set; }
    public string? Uid { get; set; }
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public bool? IsDir { get; set; }
    public double? Size { get; set; }
    public double? Modified { get; set; }
    public Func<Task<byte[]>>? Read { get; set; }
}

public sealed class PuterUser
{
    public string Username { get; set; } = "";
    public string Uuid { get; set; } = "";
}

public sealed class PuterAuth
{
    public Func<bool>? IsSignedIn { get; set; }
    public Func<Dictionary<string, object?>?, Task<object?>>? SignIn { get; set; }
    public Func<Task>? SignOut { get; set; }
    public Func<Task<PuterUser>>? GetUser { get; set; }
    public Func<Task<string?>>? GetProfilePicture { get; set; }
}

public sealed class PuterFS
{
    public Func<string, object, Dictionary<string, object?>?, Task<PuterFSItem>>? Write { get; set; }
    public Func<string, Task<byte[]>>? Read { get; set; }
    public Func<string, Dictionary<string, object?>?, Task<List<PuterFSItem>>>? Readdir { get; set; }
    public Func<string, Dictionary<string, object?>?, Task>? Delete { get; set; }
    public Func<string, string, Task<PuterFSItem>>? Rename { get; set; }
    public Func<string, string, Dictionary<string, object?>?, Task<PuterFSItem>>? Move { get; set; }
    public Func<string, Task<PuterFSItem>>? Stat { get; set; }
    public Func<string, Dictionary<string, object?>?, Task<PuterFSItem>>? Mkdir { get; set; }
    public Func<string, ShareRecipient, string, Task<List<ShareResult>>>? Share { get; set; }
    public Func<string, ShareRecipient, Task<ShareRevoke>>? Unshare { get; set; }
    public Func<string, Task<List<ShareRecord>>>? GetShares { get; set; }
    public Func<SharedListOptions?, Task<SharedListPage>>? ListShared { get; set; }
}

public sealed class PuterKV
{
    public Func<string, Task<object?>>? Get { get; set; }
    public Func<string, object?, Task<bool>>? Set { get; set; }
    public Func<string, Task<bool>>? Del { get; set; }
}

public sealed class PuterUI
{
    public Func<Dictionary<string, object?>?, Task<object?>>? ShowOpenFilePicker { get; set; }
    public Func<object?, string?, Task<PuterFSItem?>>? ShowSaveFilePicker { get; set; }
    public Action<List<PuterFSItem>>? OnLaunchedWithItems { get; set; }
    public Func<bool>? WasLaunchedWithItems { get; set; }
    public Action<string>? SetWindowTitle { get; set; }
    public Action? OnWindowClose { get; set; }
}

public sealed class PuterSDK
{
    public string? Env { get; set; }
    public string? AppID { get; set; }
    /// <summary>Closes the app's window (inside the Puter desktop).</summary>
    public Action? Exit { get; set; }
    public PuterAuth? Auth { get; set; }
    public PuterFS? Fs { get; set; }
    public PuterKV? Kv { get; set; }
    public PuterUI? Ui { get; set; }
    public PuterAI? Ai { get; set; }
}

/// <summary>An error the SDK rejects with: code, HTTP status, name and transport state.</summary>
public class PuterError : Exception
{
    public PuterError(string? message = null) : base(message ?? "") { }
    public string? Code { get; set; }
    public int? Status { get; set; }
    /// <summary>Error name, e.g. NotFoundError or QuotaExceededError.</summary>
    public string? Name { get; set; }
    /// <summary>XMLHttpRequest ready state; with status 0 the request got no answer.</summary>
    public double? ReadyState { get; set; }
    /// <summary>Some rejections carry their code in a nested error object.</summary>
    public PuterError? Error { get; set; }
}

/// <summary>A failed fetch: the TypeError the SDK rejects with when Puter cannot be reached.</summary>
public sealed class PuterNetworkError : Exception
{
    public PuterNetworkError(string message) : base(message) { }
}

public static class Puter
{
    private static PuterSDK? sdk;
    private static int accountGeneration;
    private static readonly Dictionary<string, Task<bool>> kvWrites = new();
    private static string windowTitle = "";
    private static (string? Value, double At)? pictureCache;

    /// <summary>Where the SDK script would appear (window.puter); the native host injects it.</summary>
    public static Func<PuterSDK?>? GetWindowPuter { get; set; }
    /// <summary>The host marks a script that could not be loaded (offline, blocked): nothing will arrive.</summary>
    public static Func<bool>? IsPuterLoadFailed { get; set; }
    /// <summary>Clock in milliseconds (Date.now in the browser).</summary>
    public static Func<double> NowMs { get; set; } = () => Environment.TickCount64;
    public static Func<int, Task> Delay { get; set; } = ms => Task.Delay(ms);

    private static void InvalidateQueuedKVWrites() => accountGeneration++;

    /// <summary>Waits briefly for the SDK (loaded with defer) and returns it or null.</summary>
    public static async Task<PuterSDK?> LoadPuter(double timeoutMs = 5000)
    {
        if (sdk != null) return sdk;
        var start = NowMs();
        bool Failed() => IsPuterLoadFailed?.Invoke() ?? false;
        while (GetWindowPuter?.Invoke() == null && !Failed() && NowMs() - start < timeoutMs)
        {
            await Delay(40);
        }
        sdk = GetWindowPuter?.Invoke();
        return sdk;
    }

    public static PuterSDK? Sdk() => sdk;

    public static void SetPuterForTests(PuterSDK? p)
    {
        InvalidateQueuedKVWrites();
        lock (kvWrites) kvWrites.Clear();
        sdk = p;
    }

    /// <summary>'app' inside the Puter desktop, 'web' on a normal website, 'none' without the SDK.</summary>
    public static string Env() => string.IsNullOrEmpty(sdk?.Env) ? "none" : sdk!.Env!;

    /// <summary>
    /// Inside the Puter desktop the window and its taskbar entry show the app's
    /// own title, not the page's: they name the part (and its unsaved changes) too.
    /// </summary>
    public static void SetWindowTitle(string title)
    {
        if (Env() != "app" || title == windowTitle || sdk?.Ui?.SetWindowTitle == null) return;
        windowTitle = title;
        try
        {
            sdk.Ui.SetWindowTitle(title);
        }
        catch
        {
            /* the desktop keeps its title */
        }
    }

    /// <summary>Inside the Puter desktop the session belongs to the desktop: no sign-out.</summary>
    public static bool CanSignOut() => Env() != "app" && IsSignedIn();

    public static bool IsSignedIn()
    {
        try
        {
            return sdk?.Auth?.IsSignedIn?.Invoke() ?? false;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Cloud storage is usable without triggering a sign-in prompt.</summary>
    public static bool CloudAvailable() => sdk?.Fs != null && (Env() == "app" || IsSignedIn());

    public static async Task<PuterUser?> GetUser()
    {
        if (sdk == null || !CloudAvailable()) return null;
        try
        {
            return sdk.Auth?.GetUser != null ? await sdk.Auth.GetUser() : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Profile picture as a data URL, or null. Cached briefly in memory only.</summary>
    public static async Task<string?> GetProfilePicture()
    {
        if (sdk?.Auth?.GetProfilePicture == null || !CloudAvailable()) return null;
        if (pictureCache is { } cached && NowMs() - cached.At < (cached.Value != null ? 300_000 : 60_000)) return cached.Value;
        string? value = null;
        try
        {
            var pic = await sdk.Auth.GetProfilePicture();
            value = pic is string s && s.StartsWith("data:image/", StringComparison.Ordinal) && s.Length < 2_000_000 ? s : null;
        }
        catch
        {
            value = null;
        }
        pictureCache = (value, NowMs());
        return value;
    }

    public static async Task<bool> SignIn()
    {
        if (sdk == null) throw new Exception("Puter is not available right now. Check your connection and try again.");
        InvalidateQueuedKVWrites();
        pictureCache = null;
        try
        {
            if (sdk.Auth?.SignIn != null) await sdk.Auth.SignIn(null);
        }
        catch (Exception e)
        {
            var pe = e as PuterError;
            var code = pe?.Code ?? pe?.Error?.Code;
            if (code == "auth_window_closed") return false;
            if (code == "popup_blocked") throw new Exception("The sign-in window was blocked. Allow pop-ups for this site and try again.");
            throw;
        }
        return IsSignedIn();
    }

    /// <summary>The account changed without SignIn or SignOut (puter.js's &lt;puter-user-menu&gt;): drops what belonged to the previous one.</summary>
    public static void AccountChanged()
    {
        InvalidateQueuedKVWrites();
        pictureCache = null;
    }

    public static async Task SignOut()
    {
        if (sdk == null) return;
        InvalidateQueuedKVWrites();
        pictureCache = null;
        if (sdk.Auth?.SignOut != null) await sdk.Auth.SignOut();
    }

    /// <summary>True when an error from puter.fs means the path does not exist.</summary>
    public static bool IsMissing(Exception? err)
    {
        var e = err as PuterError;
        var code = !string.IsNullOrEmpty(e?.Code) ? e!.Code : e?.Error?.Code;
        if (string.IsNullOrEmpty(code)) code = err?.Message ?? "";
        // NotFoundError: a file missing from browser storage (OPFS).
        return Regex.IsMatch(code!, "subject_does_not_exist|not_found|does not exist|404", RegexOptions.IgnoreCase) || e?.Status == 404 || e?.Name == "NotFoundError";
    }

    /// <summary>True when Puter refused a change for lack of permission (a share made view only, say).</summary>
    public static bool IsPermissionError(Exception? err)
    {
        var e = err as PuterError;
        return e?.Status == 403 || Regex.IsMatch(e?.Code ?? "", "^(forbidden|access_denied|permission_denied|not_authorized)$");
    }

    /// <summary>
    /// True when Puter could not be reached: a fetch() failure (Chrome, Firefox and
    /// Safari wording), a request the SDK rejects with its XMLHttpRequest because it
    /// got no answer, or one that timed out.
    /// </summary>
    public static bool IsNetworkError(Exception? err)
    {
        if (err == null) return false;
        var e = err as PuterError;
        if (e?.ReadyState != null && e.Status == 0) return true;
        if (e?.Code == "request_timeout") return true;
        return err is PuterNetworkError && Regex.IsMatch(err.Message ?? "", "failed to fetch|networkerror|load failed", RegexOptions.IgnoreCase);
    }

    /// <summary>Human readable error text for storage failures.</summary>
    public static string StorageError(Exception? err)
    {
        var e = err as PuterError;
        if (e?.Code == "storage_limit_reached" || e?.Status == 413) return "Your Puter storage is full. Free up space or upgrade your plan, then save again.";
        if (e?.Status == 429 || e?.Code == "too_many_requests") return "Too many requests right now. Wait a moment and try again.";
        if (IsPermissionError(err)) return "You do not have permission to change this file (it may be shared with you as view only). Save your own copy with Save As.";
        if (e?.Code == "request_timeout") return "Puter took too long to answer. Check your connection and try again.";
        if (IsNetworkError(err)) return "Puter could not be reached. Check your connection and try again.";
        if (e?.Status == 401) return "Your Puter session has ended. Sign in again, then try again.";
        if (e?.Name == "QuotaExceededError") return "This browser has run out of storage space for parts. Delete parts you no longer need, download this one, or sign in to save it to your Puter cloud.";
        return !string.IsNullOrEmpty(err?.Message) ? err!.Message : "Something went wrong while talking to Puter.";
    }

    /// <summary>Puter timestamps are Unix seconds; normalise to milliseconds.</summary>
    public static double ToMs(double? t) => t is not double v || !(v != 0) ? 0 : v < 1e12 ? v * 1000 : v;

    // Settings live in one small KV entry read on load and written on change:
    // never one key per setting, to keep reads and writes minimal.
    public const string KV_SETTINGS_KEY = "parametric:settings:v1";

    public static async Task<T?> KvGet<T>(string key)
    {
        if (sdk?.Kv?.Get == null || !CloudAvailable()) return default;
        try
        {
            var v = await sdk.Kv.Get(key);
            return v is T t ? t : default;
        }
        catch
        {
            return default;
        }
    }

    public static async Task<bool> KvSet(string key, object? value)
    {
        if (sdk?.Kv?.Set == null || !CloudAvailable()) return false;
        var target = sdk;
        var generation = accountGeneration;
        if (!TrySnapshot(value, out var snapshot)) return false;
        async Task<bool> Write()
        {
            // A queued preference belongs to the session that requested it.
            if (!ReferenceEquals(target, sdk) || generation != accountGeneration || !CloudAvailable()) return false;
            try
            {
                await target.Kv!.Set!(key, snapshot);
                return true;
            }
            catch
            {
                return false;
            }
        }
        // Different keys are independent; writes to one key must reach storage in
        // request order, even when an earlier call is slow or fails.
        Task<bool>? previous;
        lock (kvWrites) kvWrites.TryGetValue(key, out previous);
        var result = previous != null ? After(previous, Write) : Write();
        lock (kvWrites) kvWrites[key] = result;
        _ = result.ContinueWith(_ =>
        {
            lock (kvWrites)
            {
                if (kvWrites.TryGetValue(key, out var cur) && ReferenceEquals(cur, result)) kvWrites.Remove(key);
            }
        }, TaskScheduler.Default);
        return await result;
    }

    private static async Task<bool> After(Task<bool> previous, Func<Task<bool>> write)
    {
        await previous.ConfigureAwait(false);
        return await write().ConfigureAwait(false);
    }

    private static bool TrySnapshot(object? value, out object? snapshot)
    {
        snapshot = null;
        try
        {
            switch (value)
            {
                case null:
                    return true;
                case string or bool or int or long or double or float or decimal:
                    snapshot = value;
                    return true;
                case JsonNode node:
                    snapshot = node.DeepClone();
                    return true;
                default:
                    snapshot = System.Text.Json.JsonSerializer.Deserialize<JsonNode>(System.Text.Json.JsonSerializer.Serialize(value));
                    return true;
            }
        }
        catch
        {
            return false;
        }
    }
}
