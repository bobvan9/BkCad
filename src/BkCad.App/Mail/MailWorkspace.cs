// Mail workspace: hosts the bundled mail app (src/BkCad.MailApp) in WebView2.
// The page is served from an in-process virtual host (mail.bkcad.local) mapped
// to the mail-app\ folder in the program directory. Everything the page asks
// of the desktop -- its virtual file system, flags, sending, the account
// dialog -- crosses the chrome.webview message bridge handled here (see
// src/lib/host.js in the mail app).

using System.Collections.Concurrent;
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

    private sealed class UiState
    {
        public string Folder = "inbox";
        public bool Reading;
        public bool CanCompose = true;
        public bool CanReply;
        public bool CanReplyAll;
        public bool CanForward;
        public bool CanSelectAll;
        public bool HasSelection;
        public bool CanMarkAllRead;
    }

    private readonly RibbonBar _ribbon;
    private PdfWebView _webView;
    private readonly Label _fallback;
    private readonly System.Windows.Forms.Timer _quotaTimer;
    private readonly SemaphoreSlim _quotaGate = new(1, 1);
    private readonly ConcurrentDictionary<string, Upload> _uploads = new(StringComparer.Ordinal);
    private readonly object _sessionLock = new();
    private readonly object _noticeLock = new();
    private readonly object _uiLock = new();
    private readonly List<(string Name, string? Folder)> _pendingCommands = new();
    private MailAccountBook _accounts = new();
    private MailStorageSettings _storageSettings = new();
    private MailSession? _session;
    private string _sessionKey = "";
    private ThemeMode _theme = ThemeMode.System;
    private bool _started;
    private bool _pageReady;
    private bool _commandsReady;
    private long _quotaCheckedAt;
    private int _pendingTrimCount;
    private UiState _ui = new();

    private static readonly object EnvGate = new();
    private static string? _envDir;
    private static Task<CoreWebView2Environment>? _envTask;

    /// <summary>The active account (or the app name) changed.</summary>
    public event Action<string>? TitleChanged;

    /// <summary>Raised when the ribbon's Options command is chosen.</summary>
    public event Action? OptionsRequested;

    /// <summary>The account's display name, or the app name when none is set up.</summary>
    public string Title { get; private set; } = "Mail";

    public string CurrentFolder { get { lock (_uiLock) return _ui.Folder; } }
    public bool IsReading { get { lock (_uiLock) return _ui.Reading; } }
    public bool CanCompose { get { lock (_uiLock) return _ui.CanCompose; } }
    public bool CanReply { get { lock (_uiLock) return _ui.CanReply; } }
    public bool CanReplyAll { get { lock (_uiLock) return _ui.CanReplyAll; } }
    public bool CanForward { get { lock (_uiLock) return _ui.CanForward; } }
    public bool CanSelectAll { get { lock (_uiLock) return _ui.CanSelectAll; } }
    public bool HasSelection { get { lock (_uiLock) return _ui.HasSelection; } }
    public bool CanMarkAllRead { get { lock (_uiLock) return _ui.CanMarkAllRead; } }

    public MailWorkspace()
    {
        try { _accounts = MailAccountStore.Load(); }
        catch (Exception) { _accounts = new MailAccountBook(); }
        try { _storageSettings = MailStorageSettingsStore.Load(); }
        catch (Exception) { _storageSettings = new MailStorageSettings(); }
        Title = TitleFor(_accounts.Active);
        BackColor = ThemeManager.Active.BgApp;
        _fallback = new Label
        {
            TextAlign = ContentAlignment.MiddleCenter,
            Visible = false,
            Padding = new Padding(32),
        };
        _ribbon = new RibbonBar { AccessibleName = Loc.T("Mail tools"), Visible = true };
        _ribbon.SetTabs(MailRibbon.Build(this));
        _ribbon.HeightChanged += LayoutChrome;
        Controls.Add(_fallback);
        Controls.Add(_ribbon);
        CreateWebView();
        _quotaTimer = new System.Windows.Forms.Timer { Interval = 120_000 };
        _quotaTimer.Tick += (_, _) => _ = EnforceQuotaAsync(force: true);
        Resize += (_, _) => LayoutChrome();
        ApplyTheme(_theme);
        LayoutChrome();
    }

    private void CreateWebView()
    {
        _webView = new PdfWebView
        {
            DefaultBackgroundColor = ThemeManager.Active.BgApp,
        };
        Controls.Add(_webView);
        _fallback.BringToFront();
        _ribbon.BringToFront();
    }

    private void LayoutChrome()
    {
        var s = ChromeStyle.Scale(this);
        var w = ClientSize.Width;
        var h = ClientSize.Height;
        if (w <= 0 || h <= 0) return;
        var ribbonH = _ribbon.Visible ? (int)MathF.Ceiling(_ribbon.HeightCss * s) : 0;
        if (_ribbon.Visible) _ribbon.SetBounds(0, 0, w, ribbonH);
        var bodyH = Math.Max(10, h - ribbonH);
        _webView.SetBounds(0, ribbonH, w, bodyH);
        _fallback.SetBounds(0, ribbonH, w, bodyH);
    }

    /// <summary>Sends a command (compose, refresh, folder, ...) to the mail page.</summary>
    public void Execute(string name, string? folder = null)
    {
        if (string.IsNullOrEmpty(name)) return;
        bool post;
        lock (_noticeLock)
        {
            post = _commandsReady;
            if (!post) _pendingCommands.Add((name, folder));
        }
        if (post) PostCommand(name, folder);
    }

    public void RequestOptions() => OptionsRequested?.Invoke();

    private static string TitleFor(MailAccount? account) =>
        account == null ? Loc.T("Mail") : account.DisplayName;

    /// <summary>Shows and focuses the mail workspace, starting the web app on first use.</summary>
    public void Activate()
    {
        LayoutChrome();
        _ = EnsureStartedAsync();
        if (_webView.CoreWebView2 != null) _webView.Focus();
    }

    /// <summary>Reloads the mail app (re-syncing every folder from the server).</summary>
    public void Reload()
    {
        if (_webView.CoreWebView2 != null) _webView.CoreWebView2.Reload();
        else _ = EnsureStartedAsync();
    }

    public void OnLanguageChanged()
    {
        if (_fallback.Visible) _fallback.Font = ChromeStyle.Ui(13);
        _ribbon.AccessibleName = Loc.T("Mail tools");
        _ribbon.RefreshState();
        var title = TitleFor(_accounts.Active);
        if (title != Title)
        {
            Title = title;
            TitleChanged?.Invoke(Title);
        }
        if (_started && _webView.CoreWebView2 is { } core) _ = ReloadWithBootScriptAsync(core);
    }

    /// <summary>Re-reads the account book after a roamed configuration replaced it.</summary>
    internal void ReloadAccountsFromStore()
    {
        try { _accounts = MailAccountStore.Load(); }
        catch (Exception) { _accounts = new MailAccountBook(); }
        DropSession();
        UpdateTitle();
        if (_webView.CoreWebView2 is { } core) _ = ReloadWithBootScriptAsync(core);
        else if (_started) Reload();
    }

    private async Task ReloadWithBootScriptAsync(CoreWebView2 core)
    {
        // Scripts registered on document creation persist and run in order, so
        // the new language is registered last and wins, as an account change does.
        try { await core.AddScriptToExecuteOnDocumentCreatedAsync(BootScript()); }
        catch (Exception) { return; }
        try { core.Reload(); }
        catch (Exception) { }
    }

    public void ApplyTheme(ThemeMode mode)
    {
        _theme = mode;
        var theme = ThemeManager.Active;
        BackColor = theme.BgApp;
        _fallback.BackColor = theme.BgApp;
        _fallback.ForeColor = theme.FgMuted;
        _webView.DefaultBackgroundColor = theme.BgApp;
        _ribbon.Invalidate();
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
        var account = _accounts.Active;
        var boot = new Dictionary<string, object?>
        {
            ["account"] = account == null ? null : new { email = account.Email, name = account.DisplayName },
            ["lang"] = Loc.IsZh ? "zh" : "en",
        };
        return "globalThis.__bkcadMail = " + JsonSerializer.Serialize(boot) + ";";
    }

    private async Task EnsureStartedAsync()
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
            var layout = MailStorageLayout.For(_storageSettings);
            var dataDir = layout.WebViewDir;
            Directory.CreateDirectory(dataDir);
            var env = await SharedEnvironmentAsync(dataDir);
            if (IsDisposed) return;
            await _webView.EnsureCoreWebView2Async(env);
            if (IsDisposed) return;
            if (_webView.CoreWebView2 is not { } core) return;
            _fallback.Visible = false;
            _webView.Visible = true;
            _ribbon.Visible = true;
            LayoutChrome();
            lock (_noticeLock) { _pageReady = false; _commandsReady = false; }
            ResetUiState();
            core.NavigationStarting += (_, _) =>
            {
                lock (_noticeLock) { _pageReady = false; _commandsReady = false; }
                ResetUiState();
            };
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
            _quotaTimer.Start();
            core.Navigate(StartUrl);
            _ = EnforceQuotaAsync(force: true);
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
        _ribbon.Visible = false;
        _fallback.Text = message;
        _fallback.Font = ChromeStyle.Ui(13);
        _fallback.BackColor = theme.BgApp;
        _fallback.ForeColor = theme.FgMuted;
        _fallback.Visible = true;
        _fallback.BringToFront();
        LayoutChrome();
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
        if (!root.TryGetProperty("id", out var idEl))
        {
            if (type == "state")
            {
                ApplyUiState(root);
                FlushPendingNotices();
                FlushPendingCommands();
            }
            return;
        }
        _ = HandleRequestAsync(idEl.GetRawText(), type, root);
    }

    private async Task HandleRequestAsync(string idRaw, string type, JsonElement p)
    {
        FlushPendingNotices();
        _ = EnforceQuotaAsync();
        try
        {
            switch (type)
            {
                case "account.whoami":
                {
                    var account = _accounts.Active ?? throw new MailBackendException(Loc.T("No mailbox account is set up yet."));
                    ReplyOk(idRaw, AccountJson(account));
                    break;
                }
                case "account.list":
                {
                    var active = _accounts.Active;
                    ReplyOk(idRaw, _accounts.Accounts.Select(a => new Dictionary<string, object?>
                    {
                        ["email"] = a.Email,
                        ["name"] = a.DisplayName,
                        ["active"] = active != null && string.Equals(a.Email, active.Email, StringComparison.OrdinalIgnoreCase),
                    }).ToList());
                    break;
                }
                case "account.switch":
                {
                    var target = _accounts.Find(ReadString(p, "email"))
                        ?? throw new MailBackendException(Loc.T("No mailbox account is set up yet."));
                    var switched = !string.Equals(target.Email, _accounts.Active?.Email, StringComparison.OrdinalIgnoreCase);
                    if (switched)
                    {
                        _accounts.ActiveEmail = target.Email;
                        try { MailAccountStore.Save(_accounts); } catch (Exception) { }
                        DropSession();
                        UpdateTitle();
                        if (_webView.CoreWebView2 is { } core)
                        {
                            try { await core.AddScriptToExecuteOnDocumentCreatedAsync(BootScript()); }
                            catch (Exception) { }
                        }
                    }
                    ReplyOk(idRaw, new Dictionary<string, object?>
                    {
                        ["switched"] = switched,
                        ["account"] = AccountJson(target),
                    });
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
                    _ = EnforceQuotaAsync(force: true);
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

    private void UpdateTitle()
    {
        var title = TitleFor(_accounts.Active);
        if (title == Title) return;
        Title = title;
        TitleChanged?.Invoke(Title);
    }

    private async Task ApplyDialogResultAsync(MailAccountsDialogResult result, bool reloadAfter)
    {
        var nextStorage = result.Storage.Normalized();
        var oldStorage = _storageSettings;
        var storageChanged = !oldStorage.SameAs(nextStorage);
        var layoutChanged = storageChanged &&
            !MailStorageLayout.For(oldStorage).SameAs(MailStorageLayout.For(nextStorage));
        var nextBook = result.Book.Clone();
        nextBook.Normalize();
        _accounts = nextBook;
        try { MailAccountStore.Save(_accounts); }
        catch (Exception) { }
        if (layoutChanged)
        {
            await ApplyStorageLayoutAsync(nextStorage);
            UpdateTitle();
            return;
        }
        if (storageChanged)
        {
            _storageSettings = nextStorage;
            try { MailStorageSettingsStore.Save(nextStorage); }
            catch (Exception) { }
            _ = EnforceQuotaAsync(force: true);
        }
        DropSession();
        UpdateTitle();
        if (_webView.CoreWebView2 is { } core)
        {
            try { await core.AddScriptToExecuteOnDocumentCreatedAsync(BootScript()); }
            catch (Exception) { }
        }
        if (reloadAfter) Reload();
    }

    private async Task ApplyStorageLayoutAsync(MailStorageSettings next)
    {
        var from = MailStorageLayout.For(_storageSettings);
        var to = MailStorageLayout.For(next);
        DropSession();
        var wasStarted = _started;
        _started = false;
        _quotaTimer.Stop();
        lock (_noticeLock) { _pageReady = false; _commandsReady = false; }
        ResetUiState();
        var oldView = _webView;
        try
        {
            Controls.Remove(oldView);
            oldView.Dispose();
        }
        catch (Exception) { }
        try
        {
            await Task.Delay(300).ConfigureAwait(true);
            await Task.Run(() => MailStorageMigration.Migrate(from, to)).ConfigureAwait(true);
        }
        catch (Exception)
        {
            // Keep going on the new folder; unmigrated files stay in the old one.
        }
        _storageSettings = next;
        try { MailStorageSettingsStore.Save(next); }
        catch (Exception) { }
        CreateWebView();
        _ribbon.Visible = true;
        LayoutChrome();
        ApplyTheme(_theme);
        if (wasStarted && !IsDisposed) await EnsureStartedAsync();
        if (!IsDisposed) _ = EnforceQuotaAsync(force: true);
    }

    private async Task HandleAccountSettingsAsync(string idRaw)
    {
        var result = MailAccountsDialog.Show(FindForm(), _accounts, _storageSettings);
        if (result == null)
        {
            var current = _accounts.Active;
            ReplyOk(idRaw, new Dictionary<string, object?>
            {
                ["cancelled"] = true,
                ["changed"] = false,
                ["account"] = current == null ? null : AccountJson(current),
            });
            return;
        }
        var layoutChanged = !MailStorageLayout.For(_storageSettings).SameAs(MailStorageLayout.For(result.Storage));
        await ApplyDialogResultAsync(result, reloadAfter: false);
        if (layoutChanged) return;
        var active = _accounts.Active;
        ReplyOk(idRaw, new Dictionary<string, object?>
        {
            ["changed"] = true,
            ["account"] = active == null ? null : AccountJson(active),
        });
    }

    /// <summary>Opens the account manager from the desktop window (title-bar File menu).</summary>
    internal async void OpenAccountSettings(IWin32Window? owner)
    {
        var result = MailAccountsDialog.Show(owner, _accounts, _storageSettings);
        if (result == null) return;
        await ApplyDialogResultAsync(result, reloadAfter: true);
    }

    internal (MailAccountBook Book, MailStorageSettings Storage) SettingsSnapshot() =>
        (_accounts.Clone(), _storageSettings.Clone());

    /// <summary>Applies the mailbox settings edited on the Options dialog's Email page.</summary>
    internal async void ApplyAccountsFromDialog(MailAccountsDialogResult result)
    {
        await ApplyDialogResultAsync(result, reloadAfter: _started);
    }

    // Session ----------------------------------------------------------------

    private MailSession? GetSession()
    {
        var account = _accounts.Active;
        if (account == null) return null;
        lock (_sessionLock)
        {
            var key = SessionKey(account);
            if (_session != null && _sessionKey == key) return _session;
            if (_session != null) DropSessionLocked();
            _sessionKey = key;
            var dir = MailStorageLayout.For(_storageSettings).AccountDir(account.Email);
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

    // Storage quota ----------------------------------------------------------

    private async Task EnforceQuotaAsync(bool force = false)
    {
        var settings = _storageSettings;
        if (settings.LimitMb <= 0) return;
        var now = Environment.TickCount64;
        if (!force && now - Interlocked.Read(ref _quotaCheckedAt) < 30_000) return;
        if (!_quotaGate.Wait(0)) return;
        try
        {
            if (IsDisposed) return;
            Interlocked.Exchange(ref _quotaCheckedAt, Environment.TickCount64);
            var result = await Task.Run(() => MailStorageQuota.Enforce(settings));
            if (IsDisposed) return;
            if (result.StillOver)
            {
                if (_webView.CoreWebView2 is { } core)
                {
                    try { await core.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.DiskCache); }
                    catch (Exception) { }
                }
                if (!IsDisposed)
                    result = await Task.Run(() => MailStorageQuota.Enforce(settings));
            }
            if (result.Trimmed) QueueTrimNotice(result.RemovedCount);
        }
        catch (Exception)
        {
            // Storage enforcement is best-effort; never break the mail app for it.
        }
        finally
        {
            _quotaGate.Release();
        }
    }

    private void QueueTrimNotice(int count)
    {
        if (count <= 0) return;
        lock (_noticeLock)
        {
            if (_pageReady)
            {
                PostRaw($"{{\"type\":\"notice\",\"kind\":\"storage-trimmed\",\"count\":{count}}}");
                return;
            }
            _pendingTrimCount += count;
        }
    }

    private void FlushPendingNotices()
    {
        int count;
        lock (_noticeLock)
        {
            _pageReady = true;
            count = _pendingTrimCount;
            _pendingTrimCount = 0;
        }
        if (count > 0)
            PostRaw($"{{\"type\":\"notice\",\"kind\":\"storage-trimmed\",\"count\":{count}}}");
    }

    private void FlushPendingCommands()
    {
        List<(string Name, string? Folder)> commands;
        lock (_noticeLock)
        {
            _commandsReady = true;
            if (_pendingCommands.Count == 0) return;
            commands = new List<(string Name, string? Folder)>(_pendingCommands);
            _pendingCommands.Clear();
        }
        foreach (var (name, folder) in commands) PostCommand(name, folder);
    }

    private void PostCommand(string name, string? folder)
    {
        var payload = new Dictionary<string, object?> { ["type"] = "command", ["name"] = name };
        if (folder != null) payload["folder"] = folder;
        PostRaw(JsonSerializer.Serialize(payload));
    }

    private void ApplyUiState(JsonElement p)
    {
        var folder = ReadString(p, "folder");
        if (string.IsNullOrEmpty(folder)) folder = "inbox";
        lock (_uiLock)
        {
            _ui.Folder = folder;
            _ui.Reading = ReadBool(p, "reading");
            _ui.CanCompose = ReadBool(p, "canCompose", true);
            _ui.CanReply = ReadBool(p, "canReply");
            _ui.CanReplyAll = ReadBool(p, "canReplyAll");
            _ui.CanForward = ReadBool(p, "canForward");
            _ui.CanSelectAll = ReadBool(p, "canSelectAll");
            _ui.HasSelection = ReadBool(p, "hasSelection");
            _ui.CanMarkAllRead = ReadBool(p, "canMarkAllRead");
        }
        if (!IsDisposed) _ribbon.RefreshState();
    }

    private void ResetUiState()
    {
        lock (_uiLock) _ui = new UiState();
        if (!IsDisposed) _ribbon.RefreshState();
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
            _quotaTimer.Stop();
            _quotaTimer.Dispose();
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
