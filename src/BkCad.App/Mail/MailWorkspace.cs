// Mail workspace: hosts the bundled mail app (src/BkCad.MailApp) in WebView2.
// The page is served from an in-process virtual host (mail.bkcad.local) mapped
// to the mail-app\ folder in the program directory. Everything the page asks
// of the desktop -- its virtual file system, flags, sending, the account
// dialog -- crosses the chrome.webview message bridge handled here (see
// src/lib/host.js in the mail app).

using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BkCad.App.Chrome;
using BkCad.App.Pdf;
using BkCad.Editor;
using Microsoft.Web.WebView2.Core;

namespace BkCad.App.Mail;

internal sealed class MailWorkspace : Panel
{
    private const string VirtualHost = "mail.bkcad.local";
    private const string StartUrl = "https://mail.bkcad.local/index.html";
    private const int MaxUploadBytes = 128 * 1024 * 1024;

    private sealed class Upload
    {
        public byte[] Buffer = Array.Empty<byte>();
        public int Size;
    }

    private readonly PdfWebView _webView;
    private readonly Label _fallback;
    private readonly ConcurrentDictionary<string, Upload> _uploads = new(StringComparer.Ordinal);
    private readonly object _sessionLock = new();
    private MailAccount? _account;
    private MailSession? _session;
    private string _sessionKey = "";
    private ThemeMode _theme = ThemeMode.System;
    private bool _started;

    private static readonly object EnvGate = new();
    private static string? _envDir;
    private static Task<CoreWebView2Environment>? _envTask;

    /// <summary>The active account (or the app name) changed.</summary>
    public event Action<string>? TitleChanged;

    /// <summary>The account's display name, or the app name when none is set up.</summary>
    public string Title { get; private set; } = "Mail";

    public MailWorkspace()
    {
        try { _account = MailAccountStore.Load(); }
        catch (Exception) { _account = null; }
        Title = TitleFor(_account);
        BackColor = ThemeManager.Active.BgApp;
        _webView = new PdfWebView
        {
            Dock = DockStyle.Fill,
            DefaultBackgroundColor = ThemeManager.Active.BgApp,
        };
        _fallback = new Label
        {
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleCenter,
            Visible = false,
            Padding = new Padding(32),
        };
        Controls.Add(_webView);
        Controls.Add(_fallback);
        ApplyTheme(_theme);
    }

    private static string TitleFor(MailAccount? account) =>
        account == null ? Loc.T("Mail") : account.DisplayName;

    /// <summary>Shows and focuses the mail workspace, starting the web app on first use.</summary>
    public void Activate()
    {
        EnsureStarted();
        if (_webView.CoreWebView2 != null) _webView.Focus();
    }

    /// <summary>Reloads the mail app (re-syncing every folder from the server).</summary>
    public void Reload()
    {
        if (_webView.CoreWebView2 != null) _webView.CoreWebView2.Reload();
        else EnsureStarted();
    }

    public void OnLanguageChanged()
    {
        if (_fallback.Visible) _fallback.Font = ChromeStyle.Ui(13);
        var title = TitleFor(_account);
        if (title == Title) return;
        Title = title;
        TitleChanged?.Invoke(Title);
    }

    public void ApplyTheme(ThemeMode mode)
    {
        _theme = mode;
        var theme = ThemeManager.Active;
        BackColor = theme.BgApp;
        _fallback.BackColor = theme.BgApp;
        _fallback.ForeColor = theme.FgMuted;
        _webView.DefaultBackgroundColor = theme.BgApp;
        if (_webView.CoreWebView2 == null) return;
        _webView.CoreWebView2.Profile.PreferredColorScheme = mode switch
        {
            ThemeMode.Light => CoreWebView2PreferredColorScheme.Light,
            ThemeMode.Dark => CoreWebView2PreferredColorScheme.Dark,
            _ => CoreWebView2PreferredColorScheme.Auto,
        };
    }

    // WebView2 refuses a second environment with different options for one data
    // folder, so every window of the process shares a single one.
    private static Task<CoreWebView2Environment> SharedEnvironmentAsync(string dataDir)
    {
        lock (EnvGate)
        {
            if (_envTask != null && _envTask.Status is not (TaskStatus.Faulted or TaskStatus.Canceled) &&
                string.Equals(_envDir, dataDir, StringComparison.OrdinalIgnoreCase))
                return _envTask;
            _envDir = dataDir;
            _envTask = CoreWebView2Environment.CreateAsync(null, dataDir);
            return _envTask;
        }
    }

    private string BootScript()
    {
        var account = _account;
        if (account == null) return "globalThis.__bkcadMail = { account: null };";
        var json = JsonSerializer.Serialize(new { account = new { email = account.Email, name = account.DisplayName } });
        return "globalThis.__bkcadMail = " + json + ";";
    }

    private async void EnsureStarted()
    {
        if (_started) return;
        _started = true;
        var assets = Path.Combine(AppContext.BaseDirectory, "mail-app");
        if (!File.Exists(Path.Combine(assets, "index.html")))
        {
            ShowFallback(Loc.T("The mail component is missing. Reinstall BkCad to restore it."));
            return;
        }
        try
        {
            var dataDir = Path.Combine(AppStore.Dir, "mail-webview");
            Directory.CreateDirectory(dataDir);
            var env = await SharedEnvironmentAsync(dataDir);
            if (IsDisposed) return;
            await _webView.EnsureCoreWebView2Async(env);
            if (IsDisposed) return;
            if (_webView.CoreWebView2 is not { } core) return;
            var settings = core.Settings;
            settings.AreDefaultContextMenusEnabled = false;
            settings.AreDevToolsEnabled = false;
            settings.AreBrowserAcceleratorKeysEnabled = false;
            settings.IsStatusBarEnabled = false;
            settings.IsZoomControlEnabled = false;
            settings.IsBuiltInErrorPageEnabled = false;
            settings.IsPasswordAutosaveEnabled = false;
            settings.IsGeneralAutofillEnabled = false;
            settings.AreHostObjectsAllowed = false;
            core.SetVirtualHostNameToFolderMapping(VirtualHost, assets,
                CoreWebView2HostResourceAccessKind.Allow);
            core.WebMessageReceived += OnWebMessageReceived;
            core.NewWindowRequested += (_, e) => e.Handled = true;
            await core.AddScriptToExecuteOnDocumentCreatedAsync(BootScript());
            if (IsDisposed) return;
            ApplyTheme(_theme);
            core.Navigate(StartUrl);
        }
        catch (WebView2RuntimeNotFoundException)
        {
            ShowFallback(Loc.T(
                "The Microsoft Edge WebView2 runtime is not installed. Install it from https://aka.ms/webview2 to use the mail workspace."));
        }
        catch (Exception ex)
        {
            ShowFallback(Loc.F("The mail workspace could not start. {0}", ex.Message));
        }
    }

    private void ShowFallback(string message)
    {
        var theme = ThemeManager.Active;
        _webView.Visible = false;
        _fallback.Text = message;
        _fallback.Font = ChromeStyle.Ui(13);
        _fallback.BackColor = theme.BgApp;
        _fallback.ForeColor = theme.FgMuted;
        _fallback.Visible = true;
    }

    // Bridge -----------------------------------------------------------------

    private void ReplyOk(string idRaw, object? result) =>
        PostRaw($"{{\"id\":{idRaw},\"ok\":true,\"result\":{JsonSerializer.Serialize(result)}}}");

    private void ReplyError(string idRaw, string error, string? code = null) =>
        PostRaw(code == null
            ? $"{{\"id\":{idRaw},\"ok\":false,\"error\":{JsonSerializer.Serialize(error)}}}"
            : $"{{\"id\":{idRaw},\"ok\":false,\"error\":{JsonSerializer.Serialize(error)},\"code\":{JsonSerializer.Serialize(code)}}}");

    private void PostRaw(string json) => _webView.CoreWebView2?.PostWebMessageAsJson(json);

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        JsonElement root;
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            root = doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            return;
        }
        if (root.ValueKind != JsonValueKind.Object) return;
        if (!root.TryGetProperty("type", out var typeEl) || typeEl.ValueKind != JsonValueKind.String) return;
        var type = typeEl.GetString() ?? "";
        if (!root.TryGetProperty("id", out var idEl)) return;
        _ = HandleRequestAsync(idEl.GetRawText(), type, root);
    }

    private async Task HandleRequestAsync(string idRaw, string type, JsonElement p)
    {
        try
        {
            switch (type)
            {
                case "account.whoami":
                {
                    var account = _account ?? throw new MailBackendException(Loc.T("No mailbox account is set up yet."));
                    ReplyOk(idRaw, AccountJson(account));
                    break;
                }
                case "account.settings":
                {
                    // A modal dialog must not run inside WebMessageReceived itself.
                    await Task.Yield();
                    await HandleAccountSettingsAsync(idRaw);
                    break;
                }
                case "fs.readdir":
                {
                    var session = RequireSession();
                    var result = await session.ReadDirAsync(
                        ReadString(p, "path"), ReadStringOrNull(p, "cursor"),
                        ReadIntOrNull(p, "limit"), ReadBool(p, "recursive"),
                        ReadIntOrNull(p, "depth"), CancellationToken.None).ConfigureAwait(true);
                    ReplyOk(idRaw, result);
                    break;
                }
                case "fs.read":
                {
                    var session = RequireSession();
                    var result = await session.ReadAsync(
                        ReadString(p, "path"), ReadLong(p, "offset"),
                        (int)Math.Clamp(ReadLong(p, "count", 256 * 1024), 0, 4 * 1024 * 1024),
                        CancellationToken.None).ConfigureAwait(true);
                    ReplyOk(idRaw, result);
                    break;
                }
                case "fs.stat":
                {
                    var result = await RequireSession().StatAsync(ReadString(p, "path"), CancellationToken.None).ConfigureAwait(true);
                    ReplyOk(idRaw, result);
                    break;
                }
                case "fs.mkdir":
                {
                    var result = await RequireSession().MkdirAsync(ReadString(p, "path"), CancellationToken.None).ConfigureAwait(true);
                    ReplyOk(idRaw, result);
                    break;
                }
                case "fs.move":
                {
                    var result = await RequireSession().MoveAsync(ReadString(p, "from"), ReadString(p, "to"),
                        ReadStringOrNull(p, "newName"), CancellationToken.None).ConfigureAwait(true);
                    ReplyOk(idRaw, result);
                    break;
                }
                case "fs.delete":
                {
                    var result = await RequireSession().DeleteAsync(ReadString(p, "path"), CancellationToken.None).ConfigureAwait(true);
                    ReplyOk(idRaw, result);
                    break;
                }
                case "fs.write-begin":
                case "mail.send-begin":
                {
                    ReplyOk(idRaw, new Dictionary<string, object?> { ["token"] = UploadBegin(ReadLong(p, "size")) });
                    break;
                }
                case "fs.write-chunk":
                case "mail.send-chunk":
                {
                    UploadChunk(ReadString(p, "token"), ReadLong(p, "offset"), ReadString(p, "data"));
                    ReplyOk(idRaw, true);
                    break;
                }
                case "fs.write-cancel":
                case "mail.send-cancel":
                {
                    _uploads.TryRemove(ReadString(p, "token"), out _);
                    ReplyOk(idRaw, true);
                    break;
                }
                case "fs.write-end":
                {
                    var bytes = UploadEnd(ReadString(p, "token"));
                    var result = await RequireSession().WriteFileAsync(ReadString(p, "path"), bytes,
                        ReadBool(p, "overwrite", true), CancellationToken.None).ConfigureAwait(true);
                    ReplyOk(idRaw, result);
                    break;
                }
                case "mail.send-end":
                {
                    var bytes = UploadEnd(ReadString(p, "token"));
                    await RequireSession().SendAsync(bytes, CancellationToken.None).ConfigureAwait(true);
                    ReplyOk(idRaw, new Dictionary<string, object?> { ["ok"] = true });
                    break;
                }
                case "kv.get":
                {
                    var value = RequireSession().KvGet(ReadString(p, "key"));
                    ReplyOk(idRaw, value);
                    break;
                }
                case "kv.set":
                {
                    if (!p.TryGetProperty("value", out var valueEl))
                        throw new MailBackendException(Loc.T("The value to store is missing."));
                    RequireSession().KvSet(ReadString(p, "key"), valueEl);
                    ReplyOk(idRaw, true);
                    break;
                }
                case "kv.del":
                {
                    RequireSession().KvDel(ReadString(p, "key"));
                    ReplyOk(idRaw, true);
                    break;
                }
                case "kv.list":
                {
                    var result = RequireSession().KvList(ReadStringOrNull(p, "pattern"), ReadBool(p, "returnValues"),
                        ReadIntOrNull(p, "limit"), ReadStringOrNull(p, "cursor"));
                    ReplyOk(idRaw, result);
                    break;
                }
                default:
                    ReplyError(idRaw, Loc.T("Unknown request."));
                    break;
            }
        }
        catch (Exception ex) when (ex is MailBackendException backend)
        {
            ReplyError(idRaw, backend.Message, backend.Code);
        }
        catch (Exception ex)
        {
            ReplyError(idRaw, MailErrors.Describe(ex));
        }
    }

    private static Dictionary<string, object?> AccountJson(MailAccount account) => new()
    {
        ["email"] = account.Email,
        ["name"] = account.DisplayName,
        ["username"] = account.Email,
    };

    private async Task ApplyAccountAsync(MailAccount saved)
    {
        _account = saved;
        DropSession();
        var title = TitleFor(_account);
        if (title != Title)
        {
            Title = title;
            TitleChanged?.Invoke(Title);
        }
        if (_webView.CoreWebView2 is { } core)
        {
            try { await core.AddScriptToExecuteOnDocumentCreatedAsync(BootScript()); }
            catch (Exception) { }
        }
    }

    private async Task HandleAccountSettingsAsync(string idRaw)
    {
        var saved = MailAccountDialog.Show(FindForm(), _account);
        if (saved == null)
        {
            var current = _account;
            ReplyOk(idRaw, new Dictionary<string, object?>
            {
                ["cancelled"] = true,
                ["changed"] = false,
                ["account"] = current == null ? null : AccountJson(current),
            });
            return;
        }
        await ApplyAccountAsync(saved);
        ReplyOk(idRaw, new Dictionary<string, object?>
        {
            ["changed"] = true,
            ["account"] = AccountJson(saved),
        });
    }

    /// <summary>Opens the account dialog from the desktop window (title-bar File menu).</summary>
    internal async void OpenAccountSettings(IWin32Window? owner)
    {
        var saved = MailAccountDialog.Show(owner, _account);
        if (saved == null) return;
        await ApplyAccountAsync(saved);
        Reload();
    }

    // Session ----------------------------------------------------------------

    private MailSession? GetSession()
    {
        var account = _account;
        if (account == null) return null;
        lock (_sessionLock)
        {
            var key = SessionKey(account);
            if (_session != null && _sessionKey == key) return _session;
            if (_session != null) DropSessionLocked();
            _sessionKey = key;
            var dir = Path.Combine(AppStore.Dir, "mail", AccountDirName(account.Email));
            _session = new MailSession(account, dir);
            return _session;
        }
    }

    private MailSession RequireSession() =>
        GetSession() ?? throw new MailBackendException(Loc.T("No mailbox account is set up yet."));

    private void DropSession()
    {
        lock (_sessionLock) DropSessionLocked();
    }

    private void DropSessionLocked()
    {
        var old = _session;
        _session = null;
        _sessionKey = "";
        if (old != null) _ = Task.Run(async () =>
        {
            try { await old.DisposeAsync().ConfigureAwait(false); } catch (Exception) { }
        });
    }

    private static string SessionKey(MailAccount a) => string.Join('\n', a.Email, a.Username, a.Password,
        a.ImapHost, a.ImapPort, a.ImapSecurity, a.SmtpHost, a.SmtpPort, a.SmtpSecurity);

    private static string AccountDirName(string email)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(email.Trim().ToLowerInvariant()));
        return Convert.ToHexStringLower(hash)[..16];
    }

    // Uploads ----------------------------------------------------------------

    private string UploadBegin(long size)
    {
        if (size < 0 || size > MaxUploadBytes)
            throw new MailBackendException(Loc.T("The message is too large."), "too_large");
        var token = Guid.NewGuid().ToString("N");
        _uploads[token] = new Upload { Size = (int)size, Buffer = new byte[(int)size] };
        return token;
    }

    private void UploadChunk(string token, long offset, string data)
    {
        if (!_uploads.TryGetValue(token, out var up))
            throw new MailBackendException(Loc.T("The upload is no longer active."), "not_found");
        byte[] bytes;
        try { bytes = Convert.FromBase64String(data); }
        catch (FormatException) { throw new MailBackendException(Loc.T("The upload data is damaged."), "invalid_upload"); }
        if (offset < 0 || offset + bytes.Length > up.Size)
            throw new MailBackendException(Loc.T("The upload does not match its declared size."), "invalid_upload");
        Buffer.BlockCopy(bytes, 0, up.Buffer, (int)offset, bytes.Length);
    }

    private byte[] UploadEnd(string token)
    {
        if (!_uploads.TryRemove(token, out var up))
            throw new MailBackendException(Loc.T("The upload is no longer active."), "not_found");
        return up.Size == up.Buffer.Length ? up.Buffer : up.Buffer[..up.Size];
    }

    // JSON helpers -----------------------------------------------------------

    private static string ReadString(JsonElement p, string name) =>
        p.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static string? ReadStringOrNull(JsonElement p, string name) =>
        p.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool ReadBool(JsonElement p, string name, bool fallback = false) =>
        p.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? v.GetBoolean()
            : fallback;

    private static long ReadLong(JsonElement p, string name, long fallback = 0) =>
        p.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n)
            ? n
            : fallback;

    private static int? ReadIntOrNull(JsonElement p, string name)
    {
        if (!p.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.Number) return null;
        if (v.TryGetInt32(out var n)) return n;
        if (v.TryGetInt64(out var l)) return l > int.MaxValue ? int.MaxValue : l < int.MinValue ? int.MinValue : (int)l;
        return null;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            MailSession? s;
            lock (_sessionLock)
            {
                s = _session;
                _session = null;
                _sessionKey = "";
            }
            if (s != null)
            {
                try { s.DisposeAsync().AsTask().Wait(500); }
                catch (Exception) { }
            }
            _uploads.Clear();
            _webView.Dispose();
        }
        base.Dispose(disposing);
    }
}
