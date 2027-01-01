// Mail workspace: hosts the bundled mail app (src/BkCad.MailApp) in WebView2.
// The page is served from an in-process virtual host (mail.bkcad.local) mapped
// to the mail-app\ folder in the program directory. Everything the page asks
// of the desktop -- its virtual file system, flags, sending, the account
// dialog -- crosses the chrome.webview message bridge handled here (see
// src/lib/host.js in the mail app).

using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using BkCad.App.Chrome;
using BkCad.App.Pdf;
using BkCad.App.Translate;
using BkCad.Editor;
using Microsoft.Web.WebView2.Core;

namespace BkCad.App.Mail;

internal sealed class MailWorkspace : Panel
{
    private const string VirtualHost = "mail.bkcad.local";
    private const string StartUrl = "https://mail.bkcad.local/index.html";
    private const int MaxUploadBytes = 128 * 1024 * 1024;
    private const int MaxClipboardChunk = 256 * 1024;
    private const int MaxRemoteImageBytes = 32 * 1024 * 1024;
    // One picture copied inside a worksheet, and all of them together: a
    // business table holds a logo or two, not a photo album.
    private const int MaxClipboardImageBytes = 10 * 1024 * 1024;
    private const int MaxClipboardImageTotal = 40 * 1024 * 1024;
    private const int MaxClipboardImages = 20;

    private sealed class Upload
    {
        public byte[] Buffer = Array.Empty<byte>();
        public int Size;
    }

    private sealed class ClipboardFile
    {
        public string? Path;
        public byte[]? Bytes;
    }

    private sealed class UiState
    {
        public string Folder = "inbox";
        public bool CanCompose = true;
        public bool CanReply;
        public bool CanReplyAll;
        public bool CanForward;
        public bool CanSelectAll;
        public bool HasSelection;
        public bool CanMarkAllRead;
        public int UnreadCount;
    }

    private readonly RibbonBar _ribbon;
    private PdfWebView _webView;
    private readonly Label _fallback;
    private readonly System.Windows.Forms.Timer _quotaTimer;
    private readonly SemaphoreSlim _quotaGate = new(1, 1);
    private readonly ConcurrentDictionary<string, Upload> _uploads = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ClipboardFile> _clipboardFiles = new(StringComparer.Ordinal);
    private readonly object _sessionLock = new();
    private readonly object _noticeLock = new();
    private readonly object _uiLock = new();
    private readonly object _downloadsLock = new();
    private readonly HashSet<string> _reservedDownloads = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _attachmentSaveGate = new(1, 1);
    private string _attachmentFolderTicket = "";
    private string _attachmentFolderPath = "";
    private string _lastAttachmentSaveDir = "";
    private readonly List<(string Name, string? Folder)> _pendingCommands = new();
    private MailAccountBook _accounts = new();
    private MailStorageSettings _storageSettings = new();
    private MailPreferences _preferences = new();
    private bool _preferencesStored;
    private Dictionary<string, string> _shortcuts;
    private MailSession? _session;
    private string _sessionKey = "";
    // Sessions dropped while a request still runs on them: disposing them straight
    // away pulls the connection out from under that request, so they wait until the
    // last request that started before the drop has finished.
    private readonly List<MailSession> _retiringSessions = new();
    private readonly object _retireLock = new();
    private int _requestsInFlight;
    private ThemeMode _theme = ThemeMode.System;
    private bool _started;
    private bool _starting;
    private string? _pendingNotice;
    private bool _pageReady;
    private bool _commandsReady;
    private long _quotaCheckedAt;
    private int _pendingTrimCount;
    private bool _pendingPrefsNotice;
    private bool _pendingShortcutsNotice;
    private bool _pendingFoldersNotice;
    private IReadOnlyList<MailFolderInfo>? _pendingFolders;
    private readonly Dictionary<string, int> _pendingBoxSyncs = new(StringComparer.Ordinal);
    private bool _quotaRerun;
    private UiState _ui = new();

    private static readonly object EnvGate = new();
    private static string? _envDir;
    private static Task<CoreWebView2Environment>? _envTask;
    private static readonly HttpClient RemoteImageHttp = new(new SocketsHttpHandler
    {
        ConnectTimeout = TimeSpan.FromSeconds(10),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        AutomaticDecompression = DecompressionMethods.All,
        UseCookies = false,
    })
    {
        Timeout = TimeSpan.FromSeconds(30),
    };

    /// <summary>The active account (or the app name) changed.</summary>
    public event Action<string>? TitleChanged;

    /// <summary>
    /// The whole-mailbox unread total reported by the page changed: the inbox,
    /// Snoozed and every custom folder, with Trash, Sent and Drafts left out.
    /// </summary>
    public event Action<int>? UnreadCountChanged;

    /// <summary>The tray unread badge preference changed on disk or in the Options dialog.</summary>
    public event Action<bool>? TrayBadgePreferenceChanged;

    /// <summary>The account's display name, or the app name when none is set up.</summary>
    public string Title { get; private set; } = "Mail";

    public bool TrayUnreadBadgeEnabled => _preferences.TrayUnreadBadge;
    public int UnreadCount { get { lock (_uiLock) return _ui.UnreadCount; } }
    public string CurrentFolder { get { lock (_uiLock) return _ui.Folder; } }
    public bool CanCompose { get { lock (_uiLock) return _ui.CanCompose; } }
    public bool CanReply { get { lock (_uiLock) return _ui.CanReply; } }
    public bool CanReplyAll { get { lock (_uiLock) return _ui.CanReplyAll; } }
    public bool CanForward { get { lock (_uiLock) return _ui.CanForward; } }
    public bool CanSelectAll { get { lock (_uiLock) return _ui.CanSelectAll; } }
    public bool HasSelection { get { lock (_uiLock) return _ui.HasSelection; } }
    public bool CanMarkAllRead { get { lock (_uiLock) return _ui.CanMarkAllRead; } }

    public MailWorkspace()
    {
        LoadAccounts();
        try { _storageSettings = MailStorageSettingsStore.Load(); }
        catch (Exception ex)
        {
            AppLog.Warn("Mail storage settings could not be loaded; defaults used.", ex);
            _storageSettings = new MailStorageSettings();
        }
        LoadPreferences();
        _shortcuts = ModuleShortcuts.ToPayload(AppStore.LoadModuleShortcuts()[ModuleKind.Mail]);
        Title = TitleFor(_accounts.Active);
        BackColor = ModuleTheme.Ui(ModuleKind.Mail).BgApp;
        _fallback = new Label
        {
            TextAlign = ContentAlignment.MiddleCenter,
            Visible = false,
            Padding = new Padding(32),
        };
        _ribbon = new RibbonBar
        {
            AccessibleName = Loc.T("Mail tools"),
            Visible = true,
            Theme = static () => ModuleTheme.Ui(ModuleKind.Mail),
        };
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

    private void LoadAccounts()
    {
        try
        {
            _accounts = MailAccountStore.Load();
            if (_accounts.UnreadablePasswords > 0)
            {
                AppLog.Warn($"Mail: {_accounts.UnreadablePasswords} account password(s) could not be decrypted on this PC.");
                _pendingNotice = Loc.F("The password of {0} mailbox account(s) could not be read on this PC. Enter the password again in the mailbox account settings.",
                    _accounts.UnreadablePasswords);
            }
        }
        catch (MailAccountStoreException ex)
        {
            _accounts = new MailAccountBook();
            AppLog.Error("Mail accounts could not be loaded.", ex);
            _pendingNotice = ex.Message;
        }
    }

    private void LoadPreferences()
    {
        var previousBadge = _preferences.TrayUnreadBadge;
        _preferencesStored = File.Exists(MailPreferencesStore.FilePath);
        try
        {
            _preferences = MailPreferencesStore.Load();
        }
        catch (Exception ex)
        {
            AppLog.Warn("Mail preferences could not be loaded; defaults used.", ex);
            _preferences = new MailPreferences();
        }
        if (previousBadge != _preferences.TrayUnreadBadge)
            TrayBadgePreferenceChanged?.Invoke(_preferences.TrayUnreadBadge);
    }

    private void CreateWebView()
    {
        _webView = new PdfWebView
        {
            DefaultBackgroundColor = ModuleTheme.Ui(ModuleKind.Mail).BgApp,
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

    private static string TitleFor(MailAccount? account) =>
        account == null ? Loc.T("Mail") : account.DisplayName;

    /// <summary>Shows and focuses the mail workspace, starting the web app on first use.</summary>
    public void Activate()
    {
        LayoutChrome();
        // Coming back to the page re-establishes the WebView2 surface: after a GPU
        // reset the view can keep its page running but paint nothing, and the resize
        // that would rebuild the surface never happens because the size is unchanged.
        if (_started) _webView.RefreshSurface();
        if (_pendingNotice is { } notice)
        {
            _pendingNotice = null;
            MessageBox.Show(FindForm(), notice, Loc.T("Mail"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        _ = EnsureStartedAsync();
        if (_webView.CoreWebView2 != null) _webView.Focus();
    }

    /// <summary>Reloads the mail app; it lists from the local store while background sync keeps that store current.</summary>
    public void Reload()
    {
        if (_webView.CoreWebView2 != null)
        {
            // Refresh before reloading so the refresh command also cures a page that
            // still runs but paints nothing.
            _webView.RefreshSurface();
            _webView.CoreWebView2.Reload();
        }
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
        LoadAccounts();
        LoadPreferences();
        ReloadStorageFromStore();
        DropSession();
        UpdateTitle();
        if (_webView.CoreWebView2 is { } core) _ = ReloadWithBootScriptAsync(core);
        else if (_started) Reload();
    }

    private void ReloadStorageFromStore()
    {
        try
        {
            var stored = MailStorageSettingsStore.Load();
            // A folder change is carried out only by the layout switch (which moves
            // the data and recreates the web view); here only the limits, the flag
            // and the folder can be taken over while the layout stays the same.
            if (MailStorageLayout.For(stored).SameAs(MailStorageLayout.For(_storageSettings)))
                _storageSettings = stored;
        }
        catch (Exception ex)
        {
            AppLog.Warn("Mail: stored storage settings could not be reloaded after roaming.", ex);
        }
    }

    private async Task ReloadWithBootScriptAsync(CoreWebView2 core)
    {
        // Scripts registered on document creation persist and run in order, so
        // the new language is registered last and wins, as an account change does.
        try { await core.AddScriptToExecuteOnDocumentCreatedAsync(BootScript()); }
        catch (Exception ex)
        {
            AppLog.Warn("Mail: could not register the boot script.", ex);
            return;
        }
        try { core.Reload(); }
        catch (Exception ex)
        {
            AppLog.Warn("Mail: reload failed.", ex);
        }
    }

    public void ApplyTheme(ThemeMode mode)
    {
        _theme = mode;
        var theme = ModuleTheme.Ui(ModuleKind.Mail);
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
            ["account"] = account == null ? null : new
            {
                email = account.Email,
                name = account.DisplayName,
                icon = MailAccountIcons.NormalizeId(account.Icon),
            },
            ["lang"] = Loc.IsZh ? "zh" : "en",
            ["prefs"] = PreferencesPayload(_preferences),
            ["prefsStored"] = _preferencesStored,
            ["shortcuts"] = _shortcuts,
        };
        return "globalThis.__bkcadMail = " + JsonSerializer.Serialize(boot) + ";";
    }

    private static Dictionary<string, object?> PreferencesPayload(MailPreferences p) => new()
    {
        ["density"] = p.Density,
        ["undoSend"] = p.UndoSendSeconds,
        ["trayUnreadBadge"] = p.TrayUnreadBadge,
        ["signature"] = p.Signature,
        ["remindRecipientFirst"] = p.RemindRecipientFirst,
        ["remindRecipientSecond"] = p.RemindRecipientSecond,
        ["remindRecipientLater"] = p.RemindRecipientLater,
        ["remindSubjectKeywordsEnabled"] = p.RemindSubjectKeywordsEnabled ?? (p.RemindSubjectKeywords.Length > 0),
        ["remindSubjectKeywords"] = p.RemindSubjectKeywords,
        ["remindBodyKeywordsEnabled"] = p.RemindBodyKeywordsEnabled ?? (p.RemindBodyKeywords.Length > 0),
        ["remindBodyKeywords"] = p.RemindBodyKeywords,
        ["remindSenderAddressKeywordsEnabled"] = p.RemindSenderAddressKeywordsEnabled ?? (p.RemindSenderAddressKeywords.Length > 0),
        ["remindSenderAddressKeywords"] = p.RemindSenderAddressKeywords,
        ["remindRecipientAddressKeywordsEnabled"] = p.RemindRecipientAddressKeywordsEnabled ?? (p.RemindRecipientAddressKeywords.Length > 0),
        ["remindRecipientAddressKeywords"] = p.RemindRecipientAddressKeywords,
        ["remindEndReply"] = p.RemindEndReply,
        ["remindEndRead"] = p.RemindEndRead,
        ["remindEndDeleted"] = p.RemindEndDeleted,
        ["remindEndMode"] = p.RemindEndRead && !p.RemindEndReply ? "read" : "reply",
        ["remindReadSeconds"] = p.RemindReadSeconds,
        ["remindWithinDays"] = p.RemindWithinDays,
        ["signatureFormat"] = new Dictionary<string, object?>
        {
            ["fontFamily"] = p.SignatureFontFamily,
            ["fontSize"] = p.SignatureFontSize,
            ["color"] = p.SignatureColor,
            ["bold"] = p.SignatureBold,
            ["logo"] = p.SignatureLogoData.Length == 0 ? null : new Dictionary<string, object?>
            {
                ["name"] = p.SignatureLogoName,
                ["type"] = p.SignatureLogoType,
                ["data"] = p.SignatureLogoData,
            },
        },
    };

    private static MailPreferences ReadPreferences(JsonElement p, MailPreferences fallback)
    {
        var next = fallback.Clone();
        if (ReadStringOrNull(p, "density") is { } density) next.Density = density;
        if (ReadIntOrNull(p, "undoSend") is { } undo) next.UndoSendSeconds = undo;
        if (p.TryGetProperty("trayUnreadBadge", out var trayUnreadBadge) &&
            trayUnreadBadge.ValueKind is JsonValueKind.True or JsonValueKind.False)
            next.TrayUnreadBadge = trayUnreadBadge.GetBoolean();
        if (ReadStringOrNull(p, "signature") is { } signature) next.Signature = signature;

        void ReadKeywordRule(string valueKey, string enabledKey, Action<string> setValue, Action<bool?> setEnabled)
        {
            if (ReadStringOrNull(p, valueKey) is { } value)
            {
                setValue(value);
                setEnabled(null);
            }
            if (p.TryGetProperty(enabledKey, out var enabled) &&
                enabled.ValueKind is JsonValueKind.True or JsonValueKind.False)
                setEnabled(enabled.GetBoolean());
        }

        ReadKeywordRule("remindSubjectKeywords", "remindSubjectKeywordsEnabled",
            value => next.RemindSubjectKeywords = value, value => next.RemindSubjectKeywordsEnabled = value);
        ReadKeywordRule("remindBodyKeywords", "remindBodyKeywordsEnabled",
            value => next.RemindBodyKeywords = value, value => next.RemindBodyKeywordsEnabled = value);
        ReadKeywordRule("remindSenderAddressKeywords", "remindSenderAddressKeywordsEnabled",
            value => next.RemindSenderAddressKeywords = value, value => next.RemindSenderAddressKeywordsEnabled = value);
        ReadKeywordRule("remindRecipientAddressKeywords", "remindRecipientAddressKeywordsEnabled",
            value => next.RemindRecipientAddressKeywords = value, value => next.RemindRecipientAddressKeywordsEnabled = value);
        if (p.TryGetProperty("remindRecipientFirst", out var recipientFirst) &&
            recipientFirst.ValueKind is JsonValueKind.True or JsonValueKind.False)
            next.RemindRecipientFirst = recipientFirst.GetBoolean();
        if (p.TryGetProperty("remindRecipientSecond", out var recipientSecond) &&
            recipientSecond.ValueKind is JsonValueKind.True or JsonValueKind.False)
            next.RemindRecipientSecond = recipientSecond.GetBoolean();
        if (p.TryGetProperty("remindRecipientLater", out var recipientLater) &&
            recipientLater.ValueKind is JsonValueKind.True or JsonValueKind.False)
            next.RemindRecipientLater = recipientLater.GetBoolean();
        MailPreferences.ApplyLegacyReminderFields(next, p);
        var hasEndReply = p.TryGetProperty("remindEndReply", out var endReply) &&
            endReply.ValueKind is JsonValueKind.True or JsonValueKind.False;
        var hasEndRead = p.TryGetProperty("remindEndRead", out var endRead) &&
            endRead.ValueKind is JsonValueKind.True or JsonValueKind.False;
        var hasEndDeleted = p.TryGetProperty("remindEndDeleted", out var endDeleted) &&
            endDeleted.ValueKind is JsonValueKind.True or JsonValueKind.False;
        if (hasEndReply) next.RemindEndReply = endReply.GetBoolean();
        if (hasEndRead) next.RemindEndRead = endRead.GetBoolean();
        if (hasEndDeleted) next.RemindEndDeleted = endDeleted.GetBoolean();
        if (!hasEndReply && !hasEndRead && !hasEndDeleted &&
            ReadStringOrNull(p, "remindEndMode") is { } remindEndMode)
        {
            next.RemindEndReply = remindEndMode != "read";
            next.RemindEndRead = remindEndMode == "read";
        }
        if (ReadIntOrNull(p, "remindReadSeconds") is { } remindReadSeconds)
            next.RemindReadSeconds = remindReadSeconds;
        if (ReadIntOrNull(p, "remindWithinDays") is { } remindWithinDays)
            next.RemindWithinDays = remindWithinDays;
        if (p.TryGetProperty("signatureFormat", out var format) && format.ValueKind == JsonValueKind.Object)
        {
            if (ReadStringOrNull(format, "fontFamily") is { } fontFamily) next.SignatureFontFamily = fontFamily;
            if (ReadIntOrNull(format, "fontSize") is { } fontSize) next.SignatureFontSize = fontSize;
            if (ReadStringOrNull(format, "color") is { } color) next.SignatureColor = color;
            next.SignatureBold = ReadBool(format, "bold");
            if (format.TryGetProperty("logo", out var logo))
            {
                if (logo.ValueKind == JsonValueKind.Object)
                {
                    next.SignatureLogoName = ReadString(logo, "name");
                    next.SignatureLogoType = ReadString(logo, "type");
                    next.SignatureLogoData = ReadString(logo, "data");
                }
                else if (logo.ValueKind == JsonValueKind.Null)
                {
                    next.SignatureLogoName = "";
                    next.SignatureLogoType = "";
                    next.SignatureLogoData = "";
                }
            }
        }
        return next.Normalized();
    }

    private async Task EnsureStartedAsync()
    {
        if (_started || _starting) return;
        _starting = true;
        try
        {
            var assets = Path.Combine(AppContext.BaseDirectory, "mail-app");
            if (!File.Exists(Path.Combine(assets, "index.html")))
            {
                AppLog.Error("Mail workspace unavailable: mail-app/index.html is missing.");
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
                core.NewWindowRequested += OnNewWindowRequested;
                core.DownloadStarting += OnDownloadStarting;
                core.ProcessFailed += OnWebViewProcessFailed;
                await core.AddScriptToExecuteOnDocumentCreatedAsync(BootScript());
                if (IsDisposed) return;
                ApplyTheme(_theme);
                _quotaTimer.Start();
                core.Navigate(StartUrl);
                _started = true;
                _ = EnforceQuotaAsync(force: true);
            }
            catch (WebView2RuntimeNotFoundException)
            {
                AppLog.Error("Mail workspace unavailable: WebView2 runtime not found.");
                ShowFallback(Loc.T(
                    "The Microsoft Edge WebView2 runtime is not installed. Install it from https://aka.ms/webview2 to use the mail workspace."));
            }
            catch (Exception ex)
            {
                AppLog.Error("Mail workspace failed to start.", ex);
                ShowFallback(Loc.F("The mail workspace could not start. {0}", ex.Message));
            }
        }
        finally
        {
            _starting = false;
        }
    }

    private void OnWebViewProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        AppLog.Warn($"Mail: WebView2 process failure ({e.ProcessFailedKind}).");
        if (e.ProcessFailedKind != CoreWebView2ProcessFailedKind.GpuProcessExited) return;
        // The page survives a GPU process exit but the view usually comes back blank;
        // rebuild its surface rather than waiting for the next workspace switch.
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!IsDisposed) _webView.RefreshSurface();
        }));
    }

    private void ShowFallback(string message)
    {
        var theme = ModuleTheme.Ui(ModuleKind.Mail);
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

    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        if (BrowserUrl(e.Uri) is { } url)
        {
            AppInfo.OpenUrl(url);
            return;
        }
        if (ParseMailto(e.Uri) is { } draft) PostCompose(draft);
    }

    internal static string? BrowserUrl(string? raw)
    {
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return null;
        return uri.AbsoluteUri;
    }

    internal sealed record MailtoPrefill(string To, string Cc, string Subject, string Body);

    internal static MailtoPrefill? ParseMailto(string? raw)
    {
        var text = raw?.Trim();
        if (text == null || !text.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)) return null;
        var rest = text["mailto:".Length..];
        var queryStart = rest.IndexOf('?');
        var path = queryStart < 0 ? rest : rest[..queryStart];
        var query = queryStart < 0 ? "" : rest[(queryStart + 1)..];
        var to = new List<string>();
        var cc = new List<string>();
        var subject = "";
        var body = "";
        AddAddress(to, path);
        foreach (var part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = part.IndexOf('=');
            var key = DecodeMailto(equals < 0 ? part : part[..equals]).Trim().ToLowerInvariant();
            var value = equals < 0 ? "" : DecodeMailto(part[(equals + 1)..]);
            switch (key)
            {
                case "to":
                    AddAddress(to, value);
                    break;
                case "cc":
                    AddAddress(cc, value);
                    break;
                case "subject":
                    subject = SingleLine(value);
                    break;
                case "body":
                    body = value;
                    break;
            }
        }
        return new MailtoPrefill(string.Join(", ", to), string.Join(", ", cc), subject, body);
    }

    private static void AddAddress(List<string> list, string raw)
    {
        var address = SingleLine(DecodeMailto(raw));
        if (address.Length > 0) list.Add(address);
    }

    private static string SingleLine(string value) =>
        value.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ').Trim();

    private static string DecodeMailto(string value)
    {
        try { return Uri.UnescapeDataString(value); }
        catch (UriFormatException) { return value; }
    }

    private void PostCompose(MailtoPrefill draft)
    {
        var payload = new Dictionary<string, object?>
        {
            ["type"] = "command",
            ["name"] = "compose",
            ["to"] = draft.To,
            ["cc"] = draft.Cc,
            ["subject"] = draft.Subject,
            ["body"] = draft.Body,
        };
        PostRaw(JsonSerializer.Serialize(payload));
    }

    /// <summary>Redirects downloads from the mail page into the configured attachment folder.</summary>
    private void OnDownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs e)
    {
        var folder = _preferences.AttachmentFolder;
        if (string.IsNullOrWhiteSpace(folder)) return;
        var reserved = false;
        var target = "";
        try
        {
            var resolved = MailAttachmentDownloads.TryResolve(folder, e.ResultFilePath, out target, path =>
            {
                lock (_downloadsLock)
                    return _reservedDownloads.Contains(path) || File.Exists(path) || Directory.Exists(path);
            });
            if (!resolved) return;
            lock (_downloadsLock) reserved = _reservedDownloads.Add(target);
            e.ResultFilePath = target;
            var operation = e.DownloadOperation;
            if (operation != null)
            {
                operation.StateChanged += (_, _) =>
                {
                    if (operation.State is CoreWebView2DownloadState.Completed or CoreWebView2DownloadState.Interrupted)
                        lock (_downloadsLock) _reservedDownloads.Remove(target);
                };
            }
        }
        catch (Exception ex)
        {
            if (reserved) lock (_downloadsLock) _reservedDownloads.Remove(target);
            AppLog.Warn("Mail: could not redirect a download to the attachment folder; the default location is used.", ex);
        }
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        JsonElement root;
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            root = doc.RootElement.Clone();
        }
        catch (JsonException ex)
        {
            AppLog.Warn("Mail: malformed message from the page was ignored.", ex);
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
            else if (type == "mail.unread")
            {
                SetUnreadCount(ReadIntOrNull(root, "count") ?? 0);
            }
            return;
        }
        _ = HandleRequestAsync(idEl.GetRawText(), type, root);
    }

    private async Task HandleRequestAsync(string idRaw, string type, JsonElement p)
    {
        FlushPendingNotices();
        _ = EnforceQuotaAsync();
        // A session dropped while this request is still using it waits for this
        // counter to come back to zero before it is disposed.
        Interlocked.Increment(ref _requestsInFlight);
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
                        ["icon"] = MailAccountIcons.NormalizeId(a.Icon),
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
                        var nextBook = _accounts.Clone();
                        nextBook.ActiveEmail = target.Email;
                        try
                        {
                            MailAccountStore.Save(nextBook);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
                        {
                            AppLog.Error("Mail: could not save the active account.", ex);
                            throw new MailBackendException(Loc.F("Could not save the mailbox settings: {0}", ex.Message));
                        }
                        _accounts = nextBook;
                        DropSession();
                        UpdateTitle();
                        if (_webView.CoreWebView2 is { } core)
                        {
                            try { await core.AddScriptToExecuteOnDocumentCreatedAsync(BootScript()); }
                            catch (Exception ex)
                            {
                                AppLog.Warn("Mail: could not register the boot script for the switched account.", ex);
                            }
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
                case "preferences.import":
                {
                    var next = p.TryGetProperty("preferences", out var incoming) && incoming.ValueKind == JsonValueKind.Object
                        ? ReadPreferences(incoming, _preferences)
                        : _preferences.Clone().Normalized();
                    try
                    {
                        MailPreferencesStore.Save(next);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        AppLog.Error("Mail: could not save the imported preferences.", ex);
                        throw new MailBackendException(Loc.F("Could not save the mail settings: {0}", ex.Message));
                    }
                    var badgeChanged = next.TrayUnreadBadge != _preferences.TrayUnreadBadge;
                    _preferences = next;
                    _preferencesStored = true;
                    if (badgeChanged) TrayBadgePreferenceChanged?.Invoke(next.TrayUnreadBadge);
                    ReplyOk(idRaw, PreferencesPayload(_preferences));
                    break;
                }
                case "folders.list":
                {
                    var folders = await RequireSession().ListFoldersAsync(CancellationToken.None).ConfigureAwait(true);
                    ReplyOk(idRaw, folders.Select(f => new Dictionary<string, object?>
                    {
                        ["box"] = f.Box,
                        ["name"] = f.Name,
                        ["path"] = f.Path,
                        ["depth"] = f.Depth,
                    }).ToList());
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
                case "mail.view":
                {
                    var session = RequireSession();
                    var result = await session.ReadViewAsync(
                        ReadString(p, "path"), ReadLong(p, "offset"),
                        (int)Math.Clamp(ReadLong(p, "count", 256 * 1024), 0, 4 * 1024 * 1024),
                        CancellationToken.None).ConfigureAwait(true);
                    ReplyOk(idRaw, result);
                    break;
                }
                case "mail.part-open":
                {
                    var session = RequireSession();
                    var result = await session.OpenPartAsync(
                        ReadString(p, "path"), (int)Math.Clamp(ReadLong(p, "part"), 0, int.MaxValue),
                        CancellationToken.None).ConfigureAwait(true);
                    ReplyOk(idRaw, result);
                    break;
                }
                case "mail.part-read":
                {
                    ReplyOk(idRaw, RequireSession().ReadPart(
                        ReadString(p, "token"), ReadLong(p, "offset"),
                        (int)Math.Clamp(ReadLong(p, "count", 256 * 1024), 0, 4 * 1024 * 1024)));
                    break;
                }
                case "mail.part-close":
                {
                    RequireSession().ClosePart(ReadString(p, "token"));
                    ReplyOk(idRaw, true);
                    break;
                }
                case "mail.save-original":
                {
                    var source = RequireSession().MessageFilePath(ReadString(p, "path"));
                    var name = ReadStringOrNull(p, "name");
                    await Task.Yield();
                    ReplyOk(idRaw, await SaveOriginalAsync(source, name).ConfigureAwait(true));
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
                case "attachment.folder-pick":
                {
                    // A modal dialog must not run inside WebMessageReceived itself.
                    await Task.Yield();
                    ReplyOk(idRaw, await PickAttachmentFolderAsync().ConfigureAwait(true));
                    break;
                }
                case "attachment.save-begin":
                {
                    ReplyOk(idRaw, new Dictionary<string, object?> { ["token"] = UploadBegin(ReadLong(p, "size")) });
                    break;
                }
                case "attachment.save-chunk":
                {
                    UploadChunk(ReadString(p, "token"), ReadLong(p, "offset"), ReadString(p, "data"));
                    ReplyOk(idRaw, true);
                    break;
                }
                case "attachment.save-cancel":
                {
                    _uploads.TryRemove(ReadString(p, "token"), out _);
                    ReplyOk(idRaw, true);
                    break;
                }
                case "attachment.save-end":
                {
                    var bytes = UploadEnd(ReadString(p, "token"));
                    var name = ReadStringOrNull(p, "name");
                    var folder = ReadStringOrNull(p, "folder");
                    // The save dialog is modal; it must not run inside WebMessageReceived itself.
                    await Task.Yield();
                    ReplyOk(idRaw, await SaveAttachmentAsync(bytes, name, folder).ConfigureAwait(true));
                    break;
                }
                case "image.save-url":
                {
                    var url = ReadString(p, "url");
                    var name = ReadStringOrNull(p, "name");
                    var image = await DownloadRemoteImageAsync(url).ConfigureAwait(true);
                    // The save dialog is modal; it must not run inside WebMessageReceived itself.
                    await Task.Yield();
                    ReplyOk(idRaw, await SaveAttachmentAsync(image.Bytes,
                        EnsureImageExtension(name, image.Type), null, image: true).ConfigureAwait(true));
                    break;
                }
                case "image.read-url":
                {
                    var image = await DownloadRemoteImageAsync(ReadString(p, "url")).ConfigureAwait(true);
                    ReplyOk(idRaw, new Dictionary<string, object?>
                    {
                        ["data"] = Convert.ToBase64String(image.Bytes),
                        ["type"] = image.Type,
                    });
                    break;
                }
                case "mail.sync":
                {
                    var session = RequireSession();
                    await session.SyncNowAsync(CancellationToken.None).ConfigureAwait(true);
                    var replied = await session.RepliedMessageIdsAsync(CancellationToken.None).ConfigureAwait(true);
                    var flags = await session.FlaggedIdsAsync(CancellationToken.None).ConfigureAwait(true);
                    ReplyOk(idRaw, new Dictionary<string, object?>
                    {
                        ["replied"] = replied,
                        ["flags"] = flags,
                    });
                    break;
                }
                case "mail.flag":
                {
                    // Read, starred and answered live on the mail server, not in
                    // this PC's kv file, so a change made at home is the same in
                    // the office.
                    var session = RequireSession();
                    var messageId = ReadString(p, "id");
                    var flag = ParseMailFlag(ReadString(p, "flag"));
                    var on = ReadBool(p, "on", true);
                    try
                    {
                        await session.SetFlagAsync(messageId, flag, on, CancellationToken.None).ConfigureAwait(true);
                    }
                    catch (MailBackendException ex)
                    {
                        // Losing the server round-trip must not block reading
                        // mail; the page keeps its local flag either way.
                        AppLog.Warn($"Mail: could not store the {flag} state of '{messageId}' on the server: {ex.Message}");
                    }
                    ReplyOk(idRaw, true);
                    break;
                }
                case "clipboard.read":
                {
                    ReplyOk(idRaw, ReadClipboard());
                    break;
                }
                case "clipboard.file-read":
                {
                    var id = ReadString(p, "file");
                    if (!_clipboardFiles.TryGetValue(id, out var file))
                        throw new MailBackendException(Loc.T("The clipboard item is no longer available."), "not_found");
                    var offset = Math.Max(0, ReadLong(p, "offset"));
                    var count = (int)Math.Clamp(ReadLong(p, "count", MaxClipboardChunk), 0, MaxClipboardChunk);
                    byte[] data;
                    if (file.Bytes != null)
                    {
                        if (count == 0 || offset >= file.Bytes.Length)
                            data = Array.Empty<byte>();
                        else
                            data = file.Bytes.AsSpan((int)offset, (int)Math.Min(count, file.Bytes.Length - offset)).ToArray();
                    }
                    else
                    {
                        if (string.IsNullOrEmpty(file.Path) || !File.Exists(file.Path))
                            throw new MailBackendException(Loc.T("The file is no longer available."), "not_found");
                        var buffer = new byte[count];
                        var read = 0;
                        try
                        {
                            await using var stream = new FileStream(file.Path, FileMode.Open, FileAccess.Read,
                                FileShare.ReadWrite | FileShare.Delete, 64 * 1024, useAsync: true);
                            if (offset < stream.Length)
                            {
                                stream.Seek(offset, SeekOrigin.Begin);
                                while (read < count)
                                {
                                    var n = await stream.ReadAsync(buffer.AsMemory(read, count - read)).ConfigureAwait(true);
                                    if (n <= 0) break;
                                    read += n;
                                }
                            }
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            throw new MailBackendException(Loc.T("The file could not be read."), "read_failed");
                        }
                        data = read == buffer.Length ? buffer : buffer[..read];
                    }
                    ReplyOk(idRaw, new Dictionary<string, object?>
                    {
                        ["data"] = data.Length == 0 ? "" : Convert.ToBase64String(data),
                    });
                    break;
                }
                case "clipboard.file-done":
                {
                    _clipboardFiles.TryRemove(ReadString(p, "file"), out _);
                    ReplyOk(idRaw, true);
                    break;
                }
                case "mail.replied":
                {
                    var replied = await RequireSession().RepliedMessageIdsAsync(CancellationToken.None).ConfigureAwait(true);
                    ReplyOk(idRaw, replied);
                    break;
                }
                case "mail.folderIds":
                {
                    var ids = await RequireSession().FolderMessageIdsAsync(CancellationToken.None).ConfigureAwait(true);
                    ReplyOk(idRaw, ids);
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
        catch (MailBackendException backend)
        {
            ReplyError(idRaw, backend.Message, backend.Code);
        }
        catch (ObjectDisposedException)
        {
            // The session was retired while this request ran (account switch, storage
            // move, roamed settings). The page simply asks again.
            AppLog.Info($"Mail request '{type}' reached a mailbox session that was being retired; the page retries it.");
            ReplyError(idRaw, Loc.T("The mailbox is being switched. Please try again."), "retry");
        }
        catch (Exception ex)
        {
            AppLog.Error($"Mail request '{type}' failed.", ex);
            ReplyError(idRaw, MailErrors.Describe(ex));
        }
        finally
        {
            if (Interlocked.Decrement(ref _requestsInFlight) == 0) DisposeRetiredSessions();
        }
    }

    private static Dictionary<string, object?> AccountJson(MailAccount account) => new()
    {
        ["email"] = account.Email,
        ["name"] = account.DisplayName,
        ["username"] = account.Email,
        ["icon"] = MailAccountIcons.NormalizeId(account.Icon),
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
        try
        {
            MailAccountStore.Save(nextBook);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            AppLog.Error("Mail: could not save the account book.", ex);
            throw new MailBackendException(Loc.F("Could not save the mailbox settings: {0}", ex.Message));
        }
        _accounts = nextBook;
        if (layoutChanged)
        {
            await ApplyStorageLayoutAsync(nextStorage);
            UpdateTitle();
            return;
        }
        if (storageChanged)
        {
            try
            {
                MailStorageSettingsStore.Save(nextStorage);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Error("Mail: could not save the storage settings.", ex);
                throw new MailBackendException(Loc.F("Could not save the mail storage settings: {0}", ex.Message));
            }
            _storageSettings = nextStorage;
            _ = EnforceQuotaAsync(force: true);
        }
        DropSession();
        UpdateTitle();
        if (_webView.CoreWebView2 is { } core)
        {
            try { await core.AddScriptToExecuteOnDocumentCreatedAsync(BootScript()); }
            catch (Exception ex) { AppLog.Warn("Mail: could not register the boot script.", ex); }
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
        catch (Exception ex)
        {
            AppLog.Warn("Mail: could not dispose the old web view before moving storage.", ex);
        }
        var migration = new MailMigrationResult(0, 0);
        for (var attempt = 0; attempt < 6; attempt++)
        {
            try
            {
                migration = await Task.Run(() => MailStorageMigration.Migrate(from, to)).ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn("Mail: storage migration attempt failed.", ex);
                migration = new MailMigrationResult(0, 1);
            }
            if (migration.FailedFiles == 0) break;
            if (attempt < 5) await Task.Delay(300 * (attempt + 1)).ConfigureAwait(true);
        }
        if (migration.FailedFiles > 0)
        {
            AppLog.Error($"Mail: storage migration failed; {migration.FailedFiles} file(s) could not be copied from {from.Root} to {to.Root}. The old folder stays in use.");
            RestartMailView();
            if (wasStarted && !IsDisposed) await EnsureStartedAsync();
            if (!IsDisposed) _ = EnforceQuotaAsync(force: true);
            throw new MailBackendException(Loc.F(
                "Could not move the mail data to the new folder: {0} file(s) could not be copied. The old folder is still in use.",
                migration.FailedFiles));
        }
        _storageSettings = next;
        var storageSaveFailed = false;
        try
        {
            MailStorageSettingsStore.Save(next);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Error("Mail: mail data was moved, but the storage settings could not be saved.", ex);
            storageSaveFailed = true;
        }
        RestartMailView();
        if (storageSaveFailed && FindForm() is { } form)
            MessageBox.Show(form,
                Loc.T("The mail data was moved, but the new storage folder could not be saved in the settings file. It stays active until the app closes."),
                Loc.T("Mail"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
        if (wasStarted && !IsDisposed) await EnsureStartedAsync();
        if (!IsDisposed) _ = EnforceQuotaAsync(force: true);
    }

    private void RestartMailView()
    {
        CreateWebView();
        _ribbon.Visible = true;
        LayoutChrome();
        ApplyTheme(_theme);
    }

    private static readonly SemaphoreSlim RoamStorageGate = new(1, 1);

    /// <summary>Settles a mail storage folder that arrived through configuration roaming.</summary>
    internal async void ResolveRoamedStorage()
    {
        if (IsDisposed) return;
        // Let the roaming event handler return (and release its guard) before a prompt is shown.
        await Task.Yield();
        if (IsDisposed) return;
        if (!await RoamStorageGate.WaitAsync(0).ConfigureAwait(true)) return;
        try
        {
            while (!IsDisposed && MailRoamFolderStore.Take() is { } request)
            {
                try
                {
                    await ResolveRoamedFolderAsync(request).ConfigureAwait(true);
                }
                catch (Exception ex)
                {
                    AppLog.Error("Mail: the roamed storage folder could not be applied.", ex);
                }
            }
        }
        finally
        {
            RoamStorageGate.Release();
        }
    }

    private async Task ResolveRoamedFolderAsync(MailRoamFolderRequest request)
    {
        var local = _storageSettings.Normalized();
        if (local.KeepLocalFolder) return;
        var roamedFolder = (request.Folder ?? "").Trim();
        if (!MailFolderPreparation.TryLayout(local, out var from))
        {
            AppLog.Warn("Mail: the folder in use is not a valid path; the roamed folder was left for the settings dialog.");
            return;
        }
        var remote = local.Clone();
        remote.Folder = roamedFolder;
        remote.KeepLocalFolder = false;
        if (!MailFolderPreparation.TryLayout(remote, out var to))
        {
            await PromptForUnusableRoamedFolderAsync(roamedFolder, Loc.T("The folder path is not valid.")).ConfigureAwait(true);
            return;
        }
        if (to.SameAs(from)) return;
        if (roamedFolder.Length > 0)
        {
            var prepared = await PrepareFolderAsync(roamedFolder).ConfigureAwait(true);
            if (!prepared.Ok)
            {
                await PromptForUnusableRoamedFolderAsync(roamedFolder, prepared.Error).ConfigureAwait(true);
                return;
            }
            remote.Folder = prepared.Normalized;
            if (!MailFolderPreparation.TryLayout(remote, out to))
            {
                await PromptForUnusableRoamedFolderAsync(roamedFolder, Loc.T("The folder path is not valid.")).ConfigureAwait(true);
                return;
            }
            if (to.SameAs(from)) return;
        }
        if (!MailStorageMigration.Validate(from, to, out var relationError))
        {
            await PromptForUnusableRoamedFolderAsync(roamedFolder,
                relationError ?? Loc.T("The mail storage folder cannot be inside the folder already in use.")).ConfigureAwait(true);
            return;
        }
        if (local.Folder.Length == 0)
        {
            // This PC still uses the default folder: adopt the roamed folder directly.
            await SwitchStorageForRoamAsync(remote).ConfigureAwait(true);
            return;
        }
        var useCloud = MailFolderConflictDialog.Show(FindForm(), DisplayStorageFolder(local.Folder),
            DisplayStorageFolder(roamedFolder), out var alwaysKeepLocal);
        if (useCloud)
        {
            await SwitchStorageForRoamAsync(remote).ConfigureAwait(true);
            return;
        }
        if (!alwaysKeepLocal) return;
        var next = local.Clone();
        next.KeepLocalFolder = true;
        try
        {
            MailStorageSettingsStore.Save(next);
            _storageSettings = next;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Error("Mail: could not remember to keep the local storage folder.", ex);
            MessageBox.Show(FindForm(), Loc.F("Could not save the mail storage settings: {0}", ex.Message),
                Loc.T("Mail"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private static async Task<(bool Ok, string Normalized, string Error)> PrepareFolderAsync(string folder) =>
        await Task.Run(() =>
        {
            var ok = MailFolderPreparation.TryPrepare(folder, out var normalized, out var error);
            return (ok, normalized, error);
        }).ConfigureAwait(true);

    private async Task PromptForUnusableRoamedFolderAsync(string roamedFolder, string error)
    {
        var owner = FindForm();
        var message = Loc.F("The mail storage folder from the cloud cannot be used on this PC: {0}", roamedFolder) +
            Environment.NewLine + error + Environment.NewLine +
            Loc.T("Choose another folder for local mail storage.");
        MessageBox.Show(owner, message, Loc.T("Mail storage folder"), MessageBoxButtons.OK, MessageBoxIcon.Warning);

        var initial = FolderStart(_storageSettings.Folder);
        while (true)
        {
            using var folder = new FolderBrowserDialog
            {
                Description = Loc.T("Choose the folder for local mail storage"),
                UseDescriptionForTitle = true,
                SelectedPath = initial,
            };
            if (folder.ShowDialog(owner) != DialogResult.OK || string.IsNullOrWhiteSpace(folder.SelectedPath)) return;
            var chosen = folder.SelectedPath.Trim();
            var prepared = await PrepareFolderAsync(chosen).ConfigureAwait(true);
            if (!prepared.Ok)
            {
                MessageBox.Show(owner, Loc.F("The storage folder cannot be used. {0}", prepared.Error),
                    Loc.T("Mail storage folder"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                initial = FolderStart(chosen);
                continue;
            }
            var current = _storageSettings.Normalized();
            var target = current.Clone();
            target.Folder = prepared.Normalized;
            target.KeepLocalFolder = false;
            if (!MailFolderPreparation.TryLayout(current, out var from) || !MailFolderPreparation.TryLayout(target, out var to)) return;
            if (to.SameAs(from)) return;
            if (!MailStorageMigration.Validate(from, to, out var relationError))
            {
                MessageBox.Show(owner, relationError ?? Loc.T("The mail storage folder cannot be inside the folder already in use."),
                    Loc.T("Mail storage folder"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                initial = FolderStart(chosen);
                continue;
            }
            await SwitchStorageForRoamAsync(target).ConfigureAwait(true);
            return;
        }
    }

    private static string FolderStart(string? folder)
    {
        var trimmed = (folder ?? "").Trim();
        if (trimmed.Length > 0)
        {
            try
            {
                var normalized = MailStorageLayout.NormalizeFolder(trimmed);
                if (Directory.Exists(normalized)) return normalized;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                or NotSupportedException or System.Security.SecurityException)
            {
                AppLog.Warn($"Mail: storage folder path '{trimmed}' is not valid.", ex);
            }
        }
        return Directory.Exists(AppStore.Dir) ? AppStore.Dir : Path.GetTempPath();
    }

    private static string DisplayStorageFolder(string? folder)
    {
        var trimmed = (folder ?? "").Trim();
        return trimmed.Length > 0 ? trimmed : Loc.F("Default folder ({0})", AppStore.Dir);
    }

    private async Task SwitchStorageForRoamAsync(MailStorageSettings target)
    {
        try
        {
            await ApplyStorageLayoutAsync(target).ConfigureAwait(true);
        }
        catch (MailBackendException ex)
        {
            AppLog.Error("Mail: the roamed storage folder could not be applied.", ex);
            if (!IsDisposed)
                MessageBox.Show(FindForm(), ex.Message, Loc.T("Mail"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or System.Security.SecurityException)
        {
            AppLog.Error("Mail: the roamed storage folder could not be applied.", ex);
            if (!IsDisposed)
                MessageBox.Show(FindForm(), Loc.F("Could not save the mail settings: {0}", ex.Message),
                    Loc.T("Mail"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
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
        try
        {
            await ApplyDialogResultAsync(result, reloadAfter: true);
        }
        catch (Exception ex) when (ex is MailBackendException or IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            AppLog.Error("Mail: could not apply account settings.", ex);
            MessageBox.Show(owner, ex is MailBackendException ? ex.Message : Loc.F("Could not save the mailbox settings: {0}", ex.Message),
                Loc.T("Mail"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    internal (MailAccountBook Book, MailStorageSettings Storage, MailPreferences Preferences) SettingsSnapshot() =>
        (_accounts.Clone(), _storageSettings.Clone(), _preferences.Clone());

    /// <summary>Applies the mail preferences edited on the Options dialog's Email page.</summary>
    internal async void ApplyPreferencesFromDialog(MailPreferences preferences)
    {
        var next = preferences.Clone().Normalized();
        if (next.SameAs(_preferences)) return;
        try
        {
            MailPreferencesStore.Save(next);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Error("Mail: could not apply preferences from the Options dialog.", ex);
            MessageBox.Show(FindForm(), Loc.F("Could not save the mail settings: {0}", ex.Message),
                Loc.T("Mail"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        var badgeChanged = next.TrayUnreadBadge != _preferences.TrayUnreadBadge;
        _preferences = next;
        _preferencesStored = true;
        if (badgeChanged) TrayBadgePreferenceChanged?.Invoke(next.TrayUnreadBadge);
        if (_webView.CoreWebView2 is { } core)
        {
            try { await core.AddScriptToExecuteOnDocumentCreatedAsync(BootScript()); }
            catch (Exception ex) { AppLog.Warn("Mail: could not register the boot script for the new preferences.", ex); }
        }
        NotifyPreferencesChanged();
    }

    /// <summary>Applies the shortcut settings edited on the Options dialog's Email page.</summary>
    internal async void ApplyShortcutsFromDialog(
        IReadOnlyDictionary<ModuleShortcutAction, HotkeyGesture> shortcuts)
    {
        _shortcuts = ModuleShortcuts.ToPayload(ModuleShortcuts.Normalize(ModuleKind.Mail, shortcuts));
        if (_webView.CoreWebView2 is { } core)
        {
            try { await core.AddScriptToExecuteOnDocumentCreatedAsync(BootScript()); }
            catch (Exception ex) { AppLog.Warn("Mail: could not register the boot script for the new shortcuts.", ex); }
        }
        NotifyShortcutsChanged();
    }

    private void NotifyPreferencesChanged()
    {
        lock (_noticeLock)
        {
            if (_pageReady)
            {
                PostPreferencesNoticeLocked();
                return;
            }
            _pendingPrefsNotice = true;
        }
    }

    private void PostPreferencesNoticeLocked()
    {
        try
        {
            PostRaw(JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["type"] = "notice",
                ["kind"] = "preferences",
                ["preferences"] = PreferencesPayload(_preferences),
            }));
        }
        catch (Exception ex)
        {
            AppLog.Warn("Mail: preferences notice could not be posted to the page.", ex);
        }
    }

    private void NotifyShortcutsChanged()
    {
        lock (_noticeLock)
        {
            if (_pageReady)
            {
                PostShortcutsNoticeLocked();
                return;
            }
            _pendingShortcutsNotice = true;
        }
    }

    private void PostShortcutsNoticeLocked()
    {
        try
        {
            PostRaw(JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["type"] = "notice",
                ["kind"] = "shortcuts",
                ["shortcuts"] = _shortcuts,
            }));
        }
        catch (Exception ex)
        {
            AppLog.Warn("Mail: shortcuts notice could not be posted to the page.", ex);
        }
    }

    /// <summary>Applies the mailbox settings edited on the Options dialog's Email page.</summary>
    internal async void ApplyAccountsFromDialog(MailAccountsDialogResult result)
    {
        try
        {
            await ApplyDialogResultAsync(result, reloadAfter: _started);
        }
        catch (Exception ex) when (ex is MailBackendException or IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            AppLog.Error("Mail: could not apply account settings from the Options dialog.", ex);
            MessageBox.Show(FindForm(), ex is MailBackendException ? ex.Message : Loc.F("Could not save the mailbox settings: {0}", ex.Message),
                Loc.T("Mail"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    // Session ----------------------------------------------------------------

    private MailSession? GetSession()
    {
        var account = _accounts.Active;
        if (account == null) return null;
        lock (_sessionLock)
        {
            var key = SessionKey(account, _storageSettings.RecentCount, _storageSettings.SyncMinutes);
            if (_session != null && _sessionKey == key) return _session;
            if (_session != null) DropSessionLocked();
            _sessionKey = key;
            var dir = MailStorageLayout.For(_storageSettings).AccountDir(account.Email);
            _session = new MailSession(account, dir,
                recentLimit: _storageSettings.RecentCount,
                syncInterval: TimeSpan.FromMinutes(_storageSettings.SyncMinutes),
                boxSynced: OnBoxSynced, foldersChanged: OnFoldersChanged, syncCompleted: OnSyncCompleted);
            return _session;
        }
    }

    private MailSession? CurrentSession()
    {
        lock (_sessionLock) return _session;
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
        if (old == null) return;
        lock (_retireLock) _retiringSessions.Add(old);
        // Dropped from outside a request, nothing can still hold it; dropped from
        // inside one (account switch, storage move, roamed settings), it waits for
        // that request to finish, because disposing it mid-flight fails the request.
        if (Volatile.Read(ref _requestsInFlight) == 0) DisposeRetiredSessions();
    }

    /// <summary>Disposes the sessions no running request can reach any more.</summary>
    private void DisposeRetiredSessions()
    {
        MailSession[] retired;
        lock (_retireLock)
        {
            if (_retiringSessions.Count == 0) return;
            retired = _retiringSessions.ToArray();
            _retiringSessions.Clear();
        }
        _ = Task.Run(async () =>
        {
            foreach (var session in retired)
            {
                try { await session.DisposeAsync().ConfigureAwait(false); }
                catch (Exception ex) { AppLog.Warn("Mail: session dispose failed.", ex); }
            }
        });
    }

    /// <summary>A folder was refreshed in the local store: asks the page to list it again.</summary>
    private void OnBoxSynced(string box, int added)
    {
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(() => OnBoxSynced(box, added)); }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
            {
                AppLog.Warn("Mail: sync notice was dropped because the workspace is closing.", ex);
            }
            return;
        }
        if (IsDisposed) return;
        lock (_noticeLock)
        {
            if (!_pageReady)
            {
                _pendingBoxSyncs.TryGetValue(box, out var pending);
                _pendingBoxSyncs[box] = pending + added;
                return;
            }
            PostBoxSyncNoticeLocked(box, added);
        }
    }

    private void OnFoldersChanged(IReadOnlyList<MailFolderInfo> folders)
    {
        var copy = folders.ToList();
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(() => OnFoldersChanged(copy)); }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
            {
                AppLog.Warn("Mail: folder notice was dropped because the workspace is closing.", ex);
            }
            return;
        }
        if (IsDisposed) return;
        lock (_noticeLock)
        {
            if (!_pageReady)
            {
                _pendingFolders = copy;
                _pendingFoldersNotice = true;
                return;
            }
            PostFoldersNoticeLocked(copy);
        }
    }

    private void OnSyncCompleted()
    {
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(() => OnSyncCompleted()); }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
            {
                AppLog.Warn("Mail: quota check after sync was dropped because the workspace is closing.", ex);
            }
            return;
        }
        if (IsDisposed) return;
        _ = EnforceQuotaAsync(force: true);
    }

    private void PostBoxSyncNoticeLocked(string box, int added)
    {
        try
        {
            PostRaw(JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["type"] = "notice",
                ["kind"] = "mail-sync",
                ["box"] = box,
                ["added"] = added,
            }));
        }
        catch (Exception ex)
        {
            AppLog.Warn("Mail: sync notice could not be posted to the page.", ex);
        }
    }

    private void PostFoldersNoticeLocked(IReadOnlyList<MailFolderInfo> folders)
    {
        try
        {
            var payload = folders.Select(f => new Dictionary<string, object?>
            {
                ["box"] = f.Box,
                ["name"] = f.Name,
                ["path"] = f.Path,
                ["depth"] = f.Depth,
            }).ToList();
            PostRaw(JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["type"] = "notice",
                ["kind"] = "mail-folders",
                ["folders"] = payload,
            }));
        }
        catch (Exception ex)
        {
            AppLog.Warn("Mail: folder notice could not be posted to the page.", ex);
        }
    }

    private static string SessionKey(MailAccount a, int recentCount, int syncMinutes) => string.Join('\n', a.Email, a.Username, a.Password,
        a.ImapHost, a.ImapPort, a.ImapSecurity, a.SmtpHost, a.SmtpPort, a.SmtpSecurity,
        recentCount.ToString(System.Globalization.CultureInfo.InvariantCulture),
        syncMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture));

    // Storage quota ----------------------------------------------------------

    private async Task EnforceQuotaAsync(bool force = false)
    {
        if (!force && _storageSettings.LimitMb <= 0) return;
        var now = Environment.TickCount64;
        if (!force && now - Interlocked.Read(ref _quotaCheckedAt) < 30_000) return;
        if (!_quotaGate.Wait(0))
        {
            if (force) _quotaRerun = true;
            return;
        }
        try
        {
            do
            {
                _quotaRerun = false;
                if (IsDisposed) return;
                var settings = _storageSettings;
                if (settings.LimitMb <= 0) return;
                Interlocked.Exchange(ref _quotaCheckedAt, Environment.TickCount64);
                var result = await EnforceQuotaCoreAsync(settings).ConfigureAwait(true);
                if (IsDisposed) return;
                if (result.StillOver)
                {
                    if (_webView.CoreWebView2 is { } core)
                    {
                        try { await core.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.DiskCache); }
                        catch (Exception ex)
                        {
                            AppLog.Warn("Mail: WebView disk cache could not be cleared while enforcing the quota.", ex);
                        }
                    }
                    if (!IsDisposed)
                        result = await EnforceQuotaCoreAsync(settings).ConfigureAwait(true);
                }
                if (result.Trimmed) QueueTrimNotice(result.RemovedCount);
            } while (_quotaRerun && !IsDisposed);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Mail: storage quota enforcement failed.", ex);
        }
        finally
        {
            _quotaGate.Release();
        }
    }

    private async Task<MailQuotaResult> EnforceQuotaCoreAsync(MailStorageSettings settings)
    {
        var session = CurrentSession();
        if (session != null)
        {
            try
            {
                return await session.RunExclusiveAsync(
                    () => Task.Run(() => MailStorageQuota.Enforce(settings))).ConfigureAwait(true);
            }
            catch (ObjectDisposedException)
            {
                // The session was dropped while waiting; enforce without it.
            }
        }
        return await Task.Run(() => MailStorageQuota.Enforce(settings)).ConfigureAwait(true);
    }

    private void QueueTrimNotice(int count)
    {
        if (count <= 0) return;
        lock (_noticeLock)
        {
            if (_pageReady)
            {
                PostTrimNoticeLocked(count);
                return;
            }
            _pendingTrimCount += count;
        }
    }

    private void PostTrimNoticeLocked(int count)
    {
        try
        {
            PostRaw(JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["type"] = "notice",
                ["kind"] = "storage-trimmed",
                ["count"] = count,
            }));
        }
        catch (Exception ex)
        {
            AppLog.Warn("Mail: storage trimmed notice could not be posted to the page.", ex);
        }
    }

    private void FlushPendingNotices()
    {
        lock (_noticeLock)
        {
            _pageReady = true;
            if (_pendingPrefsNotice)
            {
                _pendingPrefsNotice = false;
                PostPreferencesNoticeLocked();
            }
            if (_pendingShortcutsNotice)
            {
                _pendingShortcutsNotice = false;
                PostShortcutsNoticeLocked();
            }
            if (_pendingFoldersNotice)
            {
                _pendingFoldersNotice = false;
                var folders = _pendingFolders;
                _pendingFolders = null;
                if (folders != null) PostFoldersNoticeLocked(folders);
            }
            if (_pendingBoxSyncs.Count > 0)
            {
                var boxes = _pendingBoxSyncs.ToList();
                _pendingBoxSyncs.Clear();
                foreach (var (box, added) in boxes) PostBoxSyncNoticeLocked(box, added);
            }
            var count = _pendingTrimCount;
            _pendingTrimCount = 0;
            if (count > 0) PostTrimNoticeLocked(count);
        }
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

    private void SetUnreadCount(int count)
    {
        count = Math.Clamp(count, 0, 99_999);
        var changed = false;
        lock (_uiLock)
        {
            if (_ui.UnreadCount != count)
            {
                _ui.UnreadCount = count;
                changed = true;
            }
        }
        if (changed) UnreadCountChanged?.Invoke(count);
    }

    private void ResetUiState()
    {
        var hadUnread = false;
        lock (_uiLock)
        {
            hadUnread = _ui.UnreadCount != 0;
            _ui = new UiState();
        }
        if (!IsDisposed) _ribbon.RefreshState();
        if (hadUnread) UnreadCountChanged?.Invoke(0);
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

    // Clipboard --------------------------------------------------------------

    /// <summary>
    /// What the compose context menu's Paste can use: copied files first, then
    /// text, then an image (which becomes a PNG attachment). Files are listed
    /// but not read -- the page fetches the bytes in chunks, after its own
    /// size check, through clipboard.file-read.
    /// </summary>
    private Dictionary<string, object?> ReadClipboard()
    {
        _clipboardFiles.Clear();
        var files = new List<Dictionary<string, object?>>();
        try
        {
            foreach (var path in Clipboard.GetFileDropList())
            {
                if (!File.Exists(path)) continue;
                var info = new FileInfo(path);
                var id = Guid.NewGuid().ToString("N");
                _clipboardFiles[id] = new ClipboardFile { Path = path };
                files.Add(new Dictionary<string, object?>
                {
                    ["id"] = id,
                    ["name"] = info.Name,
                    ["size"] = info.Length,
                });
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("Mail: could not read copied files from the clipboard.", ex);
        }
        if (files.Count > 0) return new Dictionary<string, object?> { ["kind"] = "files", ["files"] = files };

        // A worksheet copied in Excel sits on the clipboard as HTML as well as
        // text. Handing the markup over is what keeps it a table; the text form
        // is what turned rows and columns into one run of words.
        try
        {
            var html = ClipboardHtml();
            if (html.Length > 0)
            {
                var plain = "";
                try
                {
                    if (Clipboard.ContainsText()) plain = Clipboard.GetText();
                }
                catch (Exception ex)
                {
                    AppLog.Warn("Mail: could not read text from the clipboard.", ex);
                }
                var images = new List<Dictionary<string, object?>>();
                var payload = new Dictionary<string, object?>
                {
                    ["kind"] = "html",
                    ["html"] = RewriteClipboardImages(html, images),
                    ["text"] = plain,
                };
                if (images.Count > 0) payload["images"] = images;
                // The picture of the whole selection Excel puts on the
                // clipboard beside the markup, for "paste as picture".
                var bitmap = ClipboardBitmap();
                if (bitmap != null) payload["image"] = bitmap;
                return payload;
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("Mail: could not read markup from the clipboard.", ex);
        }

        try
        {
            if (Clipboard.ContainsText())
            {
                var text = Clipboard.GetText();
                if (!string.IsNullOrEmpty(text)) return new Dictionary<string, object?> { ["kind"] = "text", ["text"] = text };
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("Mail: could not read text from the clipboard.", ex);
        }

        try
        {
            if (Clipboard.ContainsImage())
            {
                var png = Clipboard.GetPngBytes();
                if (png is { Length: > 0 })
                {
                    var id = Guid.NewGuid().ToString("N");
                    _clipboardFiles[id] = new ClipboardFile { Bytes = png };
                    return new Dictionary<string, object?>
                    {
                        ["kind"] = "files",
                        ["files"] = new List<Dictionary<string, object?>>
                        {
                            new()
                            {
                                ["id"] = id,
                                ["name"] = "image.png",
                                ["type"] = "image/png",
                                ["size"] = png.Length,
                            },
                        },
                    };
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("Mail: could not read an image from the clipboard.", ex);
        }

        return new Dictionary<string, object?> { ["kind"] = "empty" };
    }

    /// <summary>An `<img src="…">` in copied markup, quoted either way.</summary>
    private static readonly Regex ClipboardImageSource = new(
        "(?<lead>\\bsrc\\s*=\\s*)(?<quote>[\"'])(?<src>file:[^\"'>\\s]+|data:image/[a-z0-9.+-]+;base64,[A-Za-z0-9+/=]+)\\k<quote>",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// The pictures a copied worksheet carries. Office does not put their bytes
    /// on the clipboard: it unpacks them into a temporary folder and links to
    /// them with a `file:` URL, which the page is not allowed to follow -- so a
    /// pasted table had an empty cell where the picture had been. Each link is
    /// read here and handed to the page as a clipboard file; the markup is
    /// rewritten to a token the page turns into an inline picture, which is
    /// what makes the picture travel with the message instead of arriving as a
    /// dead link.
    /// </summary>
    private string RewriteClipboardImages(string fragment, List<Dictionary<string, object?>> images)
    {
        if (fragment.IndexOf("src", StringComparison.OrdinalIgnoreCase) < 0) return fragment;
        if (fragment.IndexOf("file:", StringComparison.OrdinalIgnoreCase) < 0
            && fragment.IndexOf("data:image/", StringComparison.OrdinalIgnoreCase) < 0) return fragment;
        var total = 0;
        return ClipboardImageSource.Replace(fragment, match =>
        {
            if (images.Count >= MaxClipboardImages) return match.Value;
            var quote = match.Groups["quote"].Value;
            var (bytes, type, name) = ReadClipboardImage(match.Groups["src"].Value);
            if (bytes is not { Length: > 0 }) return match.Value;
            if (bytes.Length > MaxClipboardImageBytes || total + bytes.Length > MaxClipboardImageTotal)
                return match.Value;
            total += bytes.Length;
            var id = Guid.NewGuid().ToString("N");
            _clipboardFiles[id] = new ClipboardFile { Bytes = bytes };
            images.Add(new Dictionary<string, object?>
            {
                ["id"] = id,
                ["name"] = name,
                ["type"] = type,
                ["size"] = bytes.Length,
            });
            return $"{match.Groups["lead"].Value}{quote}bkcad-clip:{id}{quote}";
        });
    }

    /// <summary>
    /// The bytes behind one `<img src>` in copied markup, when it points at a
    /// file on this machine or at an inline `data:` image. Anything else --
    /// a web link, a Content-ID from another message -- is not this method's
    /// business and answers with nothing.
    /// </summary>
    private static (byte[]? Bytes, string Type, string Name) ReadClipboardImage(string src)
    {
        if (src.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            var comma = src.IndexOf(',');
            if (comma < 0) return (null, "", "");
            var header = src[5..comma];
            var semicolon = header.IndexOf(';');
            var media = (semicolon < 0 ? header : header[..semicolon]).Trim();
            if (!media.StartsWith("image/", StringComparison.OrdinalIgnoreCase)) return (null, "", "");
            if (!header.Contains("base64", StringComparison.OrdinalIgnoreCase)) return (null, "", "");
            try
            {
                return (Convert.FromBase64String(src[(comma + 1)..]), media, $"image.{ExtensionForType(media)}");
            }
            catch (FormatException)
            {
                return (null, "", "");
            }
        }

        if (!src.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) return (null, "", "");
        var path = Uri.UnescapeDataString(src);
        path = path.StartsWith("file:///", StringComparison.OrdinalIgnoreCase) ? path["file:///".Length..]
            : path.StartsWith("file://", StringComparison.OrdinalIgnoreCase) ? path["file://".Length..]
            : path["file:".Length..];
        path = path.Replace('/', '\\');
        try
        {
            if (!File.Exists(path)) return (null, "", "");
            var info = new FileInfo(path);
            if (info.Length <= 0 || info.Length > MaxClipboardImageBytes) return (null, "", "");
            var bytes = File.ReadAllBytes(path);
            return (bytes, ImageMediaType(TypeForExtension(path), bytes), info.Name);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"Mail: could not read the copied picture '{path}'.", ex);
            return (null, "", "");
        }
    }

    private static string TypeForExtension(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".bmp" => "image/bmp",
        ".webp" => "image/webp",
        ".tif" or ".tiff" => "image/tiff",
        ".ico" => "image/x-icon",
        ".emf" => "image/emf",
        ".wmf" => "image/wmf",
        ".svg" => "image/svg+xml",
        _ => "",
    };

    private static string ExtensionForType(string media) => media.ToLowerInvariant() switch
    {
        "image/png" => "png",
        "image/jpeg" => "jpg",
        "image/gif" => "gif",
        "image/bmp" => "bmp",
        "image/webp" => "webp",
        "image/tiff" => "tif",
        _ => "png",
    };

    /// <summary>
    /// The bitmap a copied selection sits on the clipboard as, for "paste as
    /// picture": the whole grid as one picture, exactly as the spreadsheet drew
    /// it, at the cost of being a picture rather than text.
    /// </summary>
    private Dictionary<string, object?>? ClipboardBitmap()
    {
        try
        {
            if (!Clipboard.ContainsImage()) return null;
            var png = Clipboard.GetPngBytes();
            if (png is not { Length: > 0 }) return null;
            var id = Guid.NewGuid().ToString("N");
            _clipboardFiles[id] = new ClipboardFile { Bytes = png };
            return new Dictionary<string, object?>
            {
                ["id"] = id,
                ["name"] = "image.png",
                ["type"] = "image/png",
                ["size"] = png.Length,
            };
        }
        catch (Exception ex)
        {
            AppLog.Warn("Mail: could not read the copied picture from the clipboard.", ex);
            return null;
        }
    }

    /// <summary>
    /// The markup a copied worksheet is on the clipboard as, cut down to the
    /// fragment Windows wraps it in. Answered only when it really holds a table:
    /// copying ordinary words from a browser also carries markup, and pasting
    /// that as HTML would put the page's own layout into the message.
    /// </summary>
    private static string ClipboardHtml()
    {
        if (!System.Windows.Clipboard.ContainsData(System.Windows.DataFormats.Html)) return "";
        var raw = System.Windows.Clipboard.GetData(System.Windows.DataFormats.Html) as string;
        if (string.IsNullOrEmpty(raw)) return "";
        const string start = "<!--StartFragment-->";
        const string end = "<!--EndFragment-->";
        int begin = raw.IndexOf(start, StringComparison.Ordinal);
        int finish = raw.IndexOf(end, StringComparison.Ordinal);
        string fragment;
        if (begin >= 0 && finish > begin)
        {
            fragment = raw.Substring(begin + start.Length, finish - begin - start.Length);
        }
        else
        {
            int first = raw.IndexOf('<');
            if (first < 0) return "";
            fragment = raw[first..];
        }
        return fragment.Contains("<table", StringComparison.OrdinalIgnoreCase) ? fragment : "";
    }

    // Saving attachments ------------------------------------------------------

    private readonly record struct RemoteImage(byte[] Bytes, string Type);

    /// <summary>
    /// Fetches an image shown in a message for "Save image as" or "Copy image".
    /// The page cannot read a cross-origin image, and many mail image hosts do
    /// not allow CORS, so the desktop host does the download itself. Only web
    /// URLs are accepted, the response is capped, and nothing is sent along
    /// except a plain user agent.
    /// </summary>
    private static async Task<RemoteImage> DownloadRemoteImageAsync(string rawUrl)
    {
        var url = BrowserUrl(rawUrl)
            ?? throw new MailBackendException(Loc.T("Only web links can be saved."), "invalid_url");
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) BkCad");
            request.Headers.Accept.ParseAdd("image/avif,image/webp,image/*,*/*;q=0.8");
            using var response = await RemoteImageHttp.SendAsync(request, HttpCompletionOption.ResponseHeadersRead)
                .ConfigureAwait(true);
            if (!response.IsSuccessStatusCode)
                throw new MailBackendException(Loc.T("The image could not be downloaded."), "download_failed");
            if (response.Content.Headers.ContentLength is > MaxRemoteImageBytes)
                throw new MailBackendException(Loc.T("The image is too large to save."), "too_large");
            await using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(true);
            using var buffer = new MemoryStream();
            var chunk = new byte[64 * 1024];
            int read;
            while ((read = await stream.ReadAsync(chunk).ConfigureAwait(true)) > 0)
            {
                if (buffer.Length + read > MaxRemoteImageBytes)
                    throw new MailBackendException(Loc.T("The image is too large to save."), "too_large");
                buffer.Write(chunk, 0, read);
            }
            var bytes = buffer.ToArray();
            if (bytes.Length == 0)
                throw new MailBackendException(Loc.T("The image could not be downloaded."), "download_failed");
            return new RemoteImage(bytes, ImageMediaType(response.Content.Headers.ContentType?.MediaType, bytes));
        }
        catch (MailBackendException)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            throw new MailBackendException(Loc.T("The image could not be downloaded."), "download_failed", ex);
        }
    }

    /// <summary>
    /// The image's media type: what the server declared when it is an image,
    /// otherwise the type its leading bytes show, so a CDN that answers with
    /// application/octet-stream still saves and copies as the right image.
    /// </summary>
    internal static string ImageMediaType(string? declared, ReadOnlySpan<byte> bytes)
    {
        var media = (declared ?? "").Trim().ToLowerInvariant();
        if (media.StartsWith("image/", StringComparison.Ordinal)) return media;
        if (bytes.Length >= 8
            && bytes[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }))
            return "image/png";
        if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
            return "image/jpeg";
        if (bytes.Length >= 6 && bytes[..4].SequenceEqual("GIF8"u8)) return "image/gif";
        if (bytes.Length >= 2 && bytes[..2].SequenceEqual("BM"u8)) return "image/bmp";
        if (bytes.Length >= 12 && bytes[..4].SequenceEqual("RIFF"u8) && bytes[8..12].SequenceEqual("WEBP"u8))
            return "image/webp";
        if (bytes.Length >= 12 && bytes[4..8].SequenceEqual("ftyp"u8))
        {
            var brand = bytes[8..12];
            if (brand.SequenceEqual("avif"u8) || brand.SequenceEqual("avis"u8)) return "image/avif";
        }
        var head = Encoding.UTF8.GetString(bytes[..Math.Min(bytes.Length, 512)])
            .TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        if (head.StartsWith("<svg", StringComparison.OrdinalIgnoreCase)
            || (head.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase)
                && head.Contains("<svg", StringComparison.OrdinalIgnoreCase)))
            return "image/svg+xml";
        return media;
    }

    /// <summary>
    /// Gives a remote image's suggested filename the extension its media type
    /// calls for, unless the URL already named one.
    /// </summary>
    internal static string EnsureImageExtension(string? name, string? mediaType)
    {
        var clean = MailAttachmentDownloads.SanitizeFileName(
            string.IsNullOrWhiteSpace(name) ? "image" : name);
        if (Path.GetExtension(clean).Length > 1) return clean;
        var extension = (mediaType ?? "").Trim().ToLowerInvariant() switch
        {
            "image/png" => ".png",
            "image/jpeg" or "image/jpg" => ".jpg",
            "image/gif" => ".gif",
            "image/bmp" => ".bmp",
            "image/webp" => ".webp",
            "image/avif" => ".avif",
            "image/svg+xml" => ".svg",
            "image/x-icon" or "image/vnd.microsoft.icon" => ".ico",
            _ => "",
        };
        return extension.Length == 0 ? clean : clean.TrimEnd('.') + extension;
    }

    /// <summary>
    /// "Save as": with no folder ticket the user picks the name and folder in
    /// the system save dialog; with one (from "Save all as") the file lands
    /// beside the others in the folder already chosen. Answers {saved, name,
    /// dir}, or {cancelled} when the dialog was dismissed.
    /// </summary>
    private async Task<Dictionary<string, object?>> SaveAttachmentAsync(byte[] bytes, string? suggestedName, string? folderTicket, bool image = false)
    {
        await _attachmentSaveGate.WaitAsync().ConfigureAwait(true);
        try
        {
            return string.IsNullOrEmpty(folderTicket)
                ? await SaveAttachmentWithDialogAsync(bytes, suggestedName, image).ConfigureAwait(true)
                : await SaveAttachmentIntoFolderAsync(folderTicket, bytes, suggestedName).ConfigureAwait(true);
        }
        finally
        {
            _attachmentSaveGate.Release();
        }
    }

    private async Task<Dictionary<string, object?>> SaveAttachmentWithDialogAsync(byte[] bytes, string? suggestedName, bool image = false)
    {
        var name = MailAttachmentDownloads.SanitizeFileName(suggestedName);
        using var dlg = new SaveFileDialog
        {
            Title = Loc.T(image ? "Save image" : "Save attachment"),
            Filter = MailAttachmentDownloads.DialogFilter(name, Loc.T("All files (*.*)|*.*")),
            FileName = name,
            DefaultExt = Path.GetExtension(name).TrimStart('.'),
            AddExtension = true,
            OverwritePrompt = true,
            InitialDirectory = AttachmentSaveStartDir(),
        };
        if (dlg.ShowDialog(FindForm()) != DialogResult.OK)
            return new Dictionary<string, object?> { ["cancelled"] = true };
        var target = dlg.FileName;
        await WriteAttachmentFileAsync(target, bytes, name).ConfigureAwait(true);
        var dir = Path.GetDirectoryName(target) ?? "";
        if (dir.Length > 0) _lastAttachmentSaveDir = dir;
        return new Dictionary<string, object?>
        {
            ["saved"] = true,
            ["name"] = Path.GetFileName(target),
            ["dir"] = dir,
        };
    }

    private async Task<Dictionary<string, object?>> SaveOriginalAsync(string source, string? suggestedName)
    {
        var name = MailAttachmentDownloads.SanitizeFileName(
            string.IsNullOrWhiteSpace(suggestedName) ? "message.eml" : suggestedName);
        await _attachmentSaveGate.WaitAsync().ConfigureAwait(true);
        try
        {
            using var dlg = new SaveFileDialog
            {
                Title = Loc.T("Save message"),
                Filter = MailAttachmentDownloads.DialogFilter(name, Loc.T("All files (*.*)|*.*")),
                FileName = name,
                DefaultExt = Path.GetExtension(name).TrimStart('.'),
                AddExtension = true,
                OverwritePrompt = true,
                InitialDirectory = AttachmentSaveStartDir(),
            };
            if (dlg.ShowDialog(FindForm()) != DialogResult.OK)
                return new Dictionary<string, object?> { ["cancelled"] = true };
            var target = dlg.FileName;
            await CopyFileAtomicAsync(source, target, name).ConfigureAwait(true);
            var dir = Path.GetDirectoryName(target) ?? "";
            if (dir.Length > 0) _lastAttachmentSaveDir = dir;
            return new Dictionary<string, object?>
            {
                ["saved"] = true,
                ["name"] = Path.GetFileName(target),
                ["dir"] = dir,
            };
        }
        finally
        {
            _attachmentSaveGate.Release();
        }
    }

    /// <summary>
    /// Copies the cached .eml to the target through a temporary file beside it,
    /// so a failure leaves neither a half file nor a destroyed old one.
    /// </summary>
    private static async Task CopyFileAtomicAsync(string source, string target, string? name)
    {
        if (!File.Exists(source))
            throw new MailBackendException(Loc.T("The message is no longer available."), "not_found");
        var dir = Path.GetDirectoryName(target) ?? "";
        var temp = Path.Combine(dir, "." + Path.GetFileName(target) + "." + Guid.NewGuid().ToString("N") + ".part");
        try
        {
            await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete, 128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                await input.CopyToAsync(output).ConfigureAwait(true);
            }
            File.Move(temp, target, overwrite: true);
            AppLog.Info($"Mail: saved message to {target}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or NotSupportedException or ArgumentException or System.Security.SecurityException)
        {
            try { if (File.Exists(temp)) File.Delete(temp); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn($"Mail: temporary message file could not be removed: {temp}", cleanup);
            }
            AppLog.Warn($"Mail: message '{name}' could not be saved to '{target}'.", ex);
            throw new MailBackendException(Loc.F("Could not write the file: {0}", ex.Message));
        }
    }

    private async Task<Dictionary<string, object?>> SaveAttachmentIntoFolderAsync(string ticket, byte[] bytes, string? suggestedName)
    {
        if (_attachmentFolderTicket.Length == 0 || !string.Equals(ticket, _attachmentFolderTicket, StringComparison.Ordinal))
            throw new MailBackendException(Loc.T("The save folder is no longer available."));
        var folder = _attachmentFolderPath;
        // Resolved per file so two attachments with the same name in one batch
        // (or files already in the folder) get " (1)" style suffixes.
        if (!MailAttachmentDownloads.TryResolve(folder, suggestedName, out var target))
            throw new MailBackendException(Loc.F("Could not use the folder: {0}", folder));
        await WriteAttachmentFileAsync(target, bytes, suggestedName).ConfigureAwait(true);
        _lastAttachmentSaveDir = folder;
        return new Dictionary<string, object?>
        {
            ["saved"] = true,
            ["name"] = Path.GetFileName(target),
            ["dir"] = folder,
        };
    }

    /// <summary>
    /// "Save all as": one folder picked in the system folder dialog. The ticket
    /// it hands back lets each file of the message be saved into that folder
    /// without another dialog; picking a new folder (or dismissing the dialog)
    /// retires the old ticket.
    /// </summary>
    private async Task<Dictionary<string, object?>> PickAttachmentFolderAsync()
    {
        await _attachmentSaveGate.WaitAsync().ConfigureAwait(true);
        try
        {
            using var folder = new FolderBrowserDialog
            {
                Description = Loc.T("Choose the folder to save all attachments"),
                UseDescriptionForTitle = true,
                SelectedPath = AttachmentSaveStartDir(),
            };
            if (folder.ShowDialog(FindForm()) != DialogResult.OK || string.IsNullOrWhiteSpace(folder.SelectedPath))
            {
                _attachmentFolderTicket = "";
                _attachmentFolderPath = "";
                return new Dictionary<string, object?> { ["cancelled"] = true };
            }
            string dir;
            try
            {
                dir = MailStorageLayout.NormalizeFolder(folder.SelectedPath);
                Directory.CreateDirectory(dir);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                or NotSupportedException or System.Security.SecurityException)
            {
                throw new MailBackendException(Loc.F("Could not use the folder: {0}", ex.Message));
            }
            _attachmentFolderTicket = Guid.NewGuid().ToString("N");
            _attachmentFolderPath = dir;
            _lastAttachmentSaveDir = dir;
            var trimmed = dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var leaf = Path.GetFileName(trimmed);
            return new Dictionary<string, object?>
            {
                ["ticket"] = _attachmentFolderTicket,
                ["folder"] = dir,
                ["name"] = leaf.Length > 0 ? leaf : dir,
            };
        }
        finally
        {
            _attachmentSaveGate.Release();
        }
    }

    /// <summary>Where the save dialogs start: the folder last saved into, the configured attachment folder, else Downloads.</summary>
    private string AttachmentSaveStartDir()
    {
        if (_lastAttachmentSaveDir.Length > 0 && Directory.Exists(_lastAttachmentSaveDir))
            return _lastAttachmentSaveDir;
        var configured = (_preferences.AttachmentFolder ?? "").Trim();
        if (configured.Length > 0)
        {
            try
            {
                var dir = MailStorageLayout.NormalizeFolder(configured);
                if (Directory.Exists(dir)) return dir;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                or NotSupportedException or System.Security.SecurityException)
            {
                AppLog.Warn($"Mail: attachment download folder '{configured}' is not valid.", ex);
            }
        }
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var downloads = profile.Length > 0 ? Path.Combine(profile, "Downloads") : "";
        return downloads.Length > 0 && Directory.Exists(downloads) ? downloads : "";
    }

    /// <summary>
    /// Writes through a temporary file beside the target and moves it into
    /// place, so a failed write leaves neither a half file nor a destroyed old one.
    /// </summary>
    private static async Task WriteAttachmentFileAsync(string target, byte[] bytes, string? name)
    {
        var dir = Path.GetDirectoryName(target) ?? "";
        var temp = Path.Combine(dir, "." + Path.GetFileName(target) + "." + Guid.NewGuid().ToString("N") + ".part");
        try
        {
            await File.WriteAllBytesAsync(temp, bytes).ConfigureAwait(true);
            File.Move(temp, target, overwrite: true);
            AppLog.Info($"Mail: saved attachment to {target}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or NotSupportedException or ArgumentException or System.Security.SecurityException)
        {
            try { if (File.Exists(temp)) File.Delete(temp); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn($"Mail: temporary attachment file could not be removed: {temp}", cleanup);
            }
            AppLog.Warn($"Mail: attachment '{name}' could not be saved to '{target}'.", ex);
            throw new MailBackendException(Loc.F("Could not write the file: {0}", ex.Message));
        }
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

    /// <summary>The flag names the page sends: seen, starred, answered.</summary>
    private static MailFlag ParseMailFlag(string name) => name.Trim().ToLowerInvariant() switch
    {
        "starred" or "star" or "flagged" => MailFlag.Starred,
        "answered" or "replied" => MailFlag.Answered,
        _ => MailFlag.Seen,
    };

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
            var hadUnread = false;
            lock (_uiLock)
            {
                hadUnread = _ui.UnreadCount != 0;
                _ui = new UiState();
            }
            if (hadUnread) UnreadCountChanged?.Invoke(0);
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
                catch (Exception ex)
                {
                    AppLog.Warn("Mail: session did not finish disposing within 500 ms.", ex);
                }
            }
            _uploads.Clear();
            _clipboardFiles.Clear();
            _webView.Dispose();
        }
        base.Dispose(disposing);
    }
}
