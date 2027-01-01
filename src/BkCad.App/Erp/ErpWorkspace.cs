// ERP workspace: opens the company ERP web app in WebView2 like a browser tab.
// The web app reports its session (remembered or process-only) and profile through
// the window.__bkcadErpSession bridge injected below; the roaming service picks it
// up, so BkCad never asks for the ERP password itself. BkCad owns the sign-in
// (Account\LoginDialog + ERP API) and hands this web view the session it holds, so
// the ERP pages open already signed in. A process-only session is
// handed back to the page through window.__bkcadErpRestoreSession while BkCad runs.

using System.Globalization;
using System.Text.Json;
using BkCad.App.Chrome;
using BkCad.App.Pdf;
using BkCad.App.Roam;
using BkCad.App.Translate;
using BkCad.Editor;
using Microsoft.Web.WebView2.Core;

namespace BkCad.App.Erp;

internal sealed class ErpWorkspace : Panel
{
    private const string DefaultStartUrl = "https://bkerp.cn/";

    private readonly string _bridgeNonce = Guid.NewGuid().ToString("N");
    private readonly string? _initialUrl;
    private PdfWebView _webView;
    private readonly Label _fallback;
    private Func<string>? _fallbackText;
    private ThemeMode _theme = ThemeMode.System;
    private ErpThemeSettings _erpTheme;
    private Dictionary<string, string> _shortcuts;
    private bool? _lastDark;
    private bool _started;
    private bool _starting;

    private static readonly object EnvGate = new();
    private static string? _envDir;
    private static Task<CoreWebView2Environment>? _envTask;

    private static string StartUrl
    {
        get
        {
            var env = Environment.GetEnvironmentVariable("BkCad_ERP_URL");
            return string.IsNullOrWhiteSpace(env) ? DefaultStartUrl : env.Trim();
        }
    }

    public ErpWorkspace(string? initialUrl = null)
    {
        _initialUrl = NormalizeWebUrl(initialUrl);
        _erpTheme = ErpThemeStore.Load();
        _shortcuts = ModuleShortcuts.ToPayload(AppStore.LoadModuleShortcuts()[ModuleKind.Erp]);
        ErpThemeStore.Changed += OnErpThemePreferenceChanged;
        BackColor = ModuleTheme.Ui(ModuleKind.Erp).BgApp;
        _fallback = new Label
        {
            TextAlign = ContentAlignment.MiddleCenter,
            Visible = false,
            Padding = new Padding(32),
        };
        Controls.Add(_fallback);
        CreateWebView();
        Resize += (_, _) => LayoutChrome();
        ApplyTheme(_theme);
        LayoutChrome();
    }

    private void CreateWebView()
    {
        _webView = new PdfWebView
        {
            DefaultBackgroundColor = ModuleTheme.Ui(ModuleKind.Erp).BgApp,
        };
        Controls.Add(_webView);
        _fallback.BringToFront();
    }

    private void LayoutChrome()
    {
        var w = ClientSize.Width;
        var h = ClientSize.Height;
        if (w <= 0 || h <= 0) return;
        _webView.SetBounds(0, 0, w, h);
        _fallback.SetBounds(0, 0, w, h);
    }

    private static string? NormalizeWebUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        var trimmed = url.Trim();
        return Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) &&
               (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            ? trimmed
            : null;
    }

    public string? CurrentUrl => NormalizeWebUrl(_webView.CoreWebView2?.Source);

    private string EntryUrl => _initialUrl ?? StartUrl;

    /// <summary>Shows and focuses the ERP page, starting WebView2 on first use.</summary>
    public void Activate()
    {
        LayoutChrome();
        if (!RequireAccount()) return;
        _ = EnsureStartedAsync();
        if (_webView.CoreWebView2 != null) _webView.Focus();
    }

    public void Reload()
    {
        if (!RequireAccount()) return;
        if (_webView.CoreWebView2 != null) _webView.CoreWebView2.Reload();
        else _ = EnsureStartedAsync();
    }

    public void GoHome()
    {
        if (!RequireAccount()) return;
        if (_webView.CoreWebView2 != null) _webView.CoreWebView2.Navigate(StartUrl);
        else _ = EnsureStartedAsync();
    }

    /// <summary>
    /// The page runs only while BkCad holds an account: the ERP web app never asks for
    /// the password inside the workspace, so without a session it would show its own
    /// login form, which is what this panel replaces.
    /// </summary>
    private bool RequireAccount()
    {
        if (RoamService.Shared.Connected)
        {
            RevealPage();
            return true;
        }
        ShowFallback(() => Loc.T("Sign in to BkCad to open the ERP workspace."));
        return false;
    }

    private void RevealPage()
    {
        if (!_fallback.Visible) return;
        _fallback.Visible = false;
        _webView.Visible = true;
        _webView.BringToFront();
    }

    /// <summary>Follows the app session: the page clears on sign-out and boots afresh on sign-in.</summary>
    internal void OnSessionChanged(bool active)
    {
        if (IsDisposed) return;
        if (!active)
        {
            if (_webView.CoreWebView2 is { } core)
            {
                try { core.Navigate("about:blank"); }
                catch (Exception ex) { AppLog.Warn("ERP: the page could not be cleared after signing out.", ex); }
            }
            RequireAccount();
            return;
        }
        if (!RequireAccount()) return;
        if (_webView.CoreWebView2 is not { } page) return;
        // The page is either blanked or parked on its own login form: open the entry again
        // so it asks the host for the session BkCad just obtained.
        try { page.Navigate(EntryUrl); }
        catch (Exception ex) { AppLog.Warn("ERP: the page could not be reopened after signing in.", ex); }
    }

    /// <summary>Opens the current ERP page (or the start page) in the system browser.</summary>
    public void OpenExternal()
    {
        AppInfo.OpenUrl(CurrentUrl ?? StartUrl);
    }

    /// <summary>Shows a short transient notice on top of the ERP page.</summary>
    public void ShowNotice(string message)
    {
        if (_webView.CoreWebView2 is not { } core) return;
        var theme = ThemeManager.Active;
        var bg = theme.IsDark ? "rgba(38,43,52,.96)" : "rgba(255,255,255,.97)";
        var fg = theme.IsDark ? "#e8eaed" : "#1f2328";
        var border = theme.IsDark ? "rgba(255,255,255,.16)" : "rgba(0,0,0,.14)";
        var json = JsonSerializer.Serialize(message);
        var script =
            "(function(m){try{" +
            "var id='__bkcad_notice';" +
            "var el=document.getElementById(id);" +
            "if(!el){el=document.createElement('div');el.id=id;" +
            "el.style.cssText='position:fixed;left:50%;top:16px;transform:translateX(-50%);z-index:2147483647;" +
            "padding:8px 16px;border-radius:6px;font:13px/1.4 system-ui,\"Microsoft YaHei\",sans-serif;" +
            "pointer-events:none;box-shadow:0 2px 12px rgba(0,0,0,.18);max-width:80vw;';" +
            "(document.body||document.documentElement).appendChild(el);}" +
            $"el.style.background='{bg}';el.style.color='{fg}';el.style.border='1px solid {border}';" +
            "el.textContent=m;" +
            "clearTimeout(window.__bkcadNoticeTimer);" +
            "window.__bkcadNoticeTimer=setTimeout(function(){var e=document.getElementById(id);if(e)e.remove();},2600);" +
            "}catch(e){}})(" + json + ");";
        _ = ExecuteNoticeAsync(core, script);
    }

    private static async Task ExecuteNoticeAsync(CoreWebView2 core, string script)
    {
        try { await core.ExecuteScriptAsync(script); }
        catch (Exception ex)
        {
            AppLog.Warn("ERP: notice could not be shown on the page.", ex);
        }
    }

    public void OnLanguageChanged()
    {
        if (_fallback.Visible && _fallbackText != null)
        {
            _fallback.Font = ChromeStyle.Ui(13);
            _fallback.Text = _fallbackText();
        }
    }

    public void ApplyTheme(ThemeMode mode)
    {
        _theme = mode;
        var theme = ModuleTheme.Ui(ModuleKind.Erp);
        BackColor = theme.BgApp;
        _fallback.BackColor = theme.BgApp;
        _fallback.ForeColor = theme.FgMuted;
        _webView.DefaultBackgroundColor = theme.BgApp;
        var dark = ThemeManager.Active.IsDark;
        var changed = _lastDark is bool previous && previous != dark;
        _lastDark = dark;
        if (changed) _ = PushErpThemeAsync();
    }

    private void OnErpThemePreferenceChanged(ErpThemeSettings next)
    {
        var old = _erpTheme;
        _erpTheme = next.Normalized();
        if (!_erpTheme.FollowAppTheme) return;
        var dark = ThemeManager.Active.IsDark;
        if (!old.FollowAppTheme || old.Resolve(dark) != _erpTheme.Resolve(dark))
            _ = PushErpThemeAsync();
    }

    internal async void ApplyShortcuts(IReadOnlyDictionary<ModuleShortcutAction, HotkeyGesture> shortcuts)
    {
        _shortcuts = ModuleShortcuts.ToPayload(ModuleShortcuts.Normalize(ModuleKind.Erp, shortcuts));
        if (_webView.CoreWebView2 is { } core)
        {
            try { await core.AddScriptToExecuteOnDocumentCreatedAsync(HostScript()); }
            catch (Exception ex) { AppLog.Warn("ERP: could not register the boot script for the new shortcuts.", ex); }
        }
        await PushShortcutsAsync();
    }

    private async Task PushShortcutsAsync()
    {
        if (_webView.CoreWebView2 is not { } core) return;
        var json = JsonSerializer.Serialize(_shortcuts);
        var script = "(function(m){try{window.__bkcadErpShortcuts=m||{};}catch(e){}})(" + json + ");";
        try
        {
            await core.ExecuteScriptAsync(script);
        }
        catch (Exception ex)
        {
            AppLog.Warn("ERP: shortcuts could not be applied to the page.", ex);
        }
    }

    private async Task PushErpThemeAsync()
    {
        var settings = _erpTheme;
        if (!settings.FollowAppTheme) return;
        if (_webView.CoreWebView2 is not { } core) return;
        var theme = settings.Resolve(ThemeManager.Active.IsDark);
        var css = JsonSerializer.Serialize(ErpThemes.CssClass(theme));
        var value = ((int)theme).ToString(CultureInfo.InvariantCulture);
        var script = "(function(){try{if(typeof window.bkDesktopApplyTheme==='function')window.bkDesktopApplyTheme(" +
                     value + "," + css + ");}catch(e){}})();";
        try
        {
            await core.ExecuteScriptAsync(script);
        }
        catch (Exception ex)
        {
            AppLog.Warn("ERP: theme could not be applied to the page.", ex);
        }
    }

    internal static Task<CoreWebView2Environment> SharedEnvironmentAsync(string dataDir)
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

    private string HostScript()
    {
        var nonce = JsonSerializer.Serialize(_bridgeNonce);
        var shortcutsJson = JsonSerializer.Serialize(_shortcuts);
        return $$"""
            (function () {
              var nonce = {{nonce}};
              var configuredShortcuts = {{shortcutsJson}};
              var pending = {};
              var seq = 0;
              function post(type, extra) {
                try {
                  if (!window.chrome || !window.chrome.webview) return;
                  var msg = { type: type, nonce: nonce };
                  if (extra) { for (var k in extra) { if (Object.prototype.hasOwnProperty.call(extra, k)) msg[k] = extra[k]; } }
                  window.chrome.webview.postMessage(msg);
                } catch (e) { }
              }
              if (!window.__bkcadErpBridgeInstalled) {
                window.__bkcadErpBridgeInstalled = true;
                try {
                  if (window.chrome && window.chrome.webview && window.chrome.webview.addEventListener) {
                    window.chrome.webview.addEventListener("message", function (ev) {
                      var msg = ev && ev.data;
                      if (!msg || msg.type !== "bkcad.erp.hostSession" || msg.nonce !== nonce) return;
                      var cb = pending[msg.id];
                      if (!cb) return;
                      delete pending[msg.id];
                      try { cb(msg.session || null); } catch (e) { }
                    });
                  }
                } catch (e) { }
              }
              window.__bkcadErpSession = function (payload) {
                if (!payload) return;
                post("bkcad.erp.session", {
                  username: String(payload.username || ""),
                  accessToken: String(payload.accessToken || ""),
                  remember: payload.remember !== false,
                  profile: payload.profile || null
                });
              };
              window.__bkcadErpRestoreSession = function () {
                return new Promise(function (resolve) {
                  try {
                    if (!window.chrome || !window.chrome.webview) { resolve(null); return; }
                    var id = ++seq;
                    pending[id] = resolve;
                    post("bkcad.erp.restoreRequest", { id: id });
                    setTimeout(function () {
                      if (pending[id]) { delete pending[id]; resolve(null); }
                    }, 3000);
                  } catch (e) { resolve(null); }
                });
              };
              window.__bkcadErpClear = function () { post("bkcad.erp.clear"); };
              window.__bkcadErpThemePicked = function (theme) {
                var n = Number(theme);
                if (!isFinite(n)) return;
                post("bkcad.erp.themePicked", { theme: n });
              };
              window.__bkcadErpShortcuts = configuredShortcuts;
              var shortcutPunct = ";=,-./`[]\\'";
              var shortcutNamed = {
                " ": "Space", spacebar: "Space", tab: "Tab", enter: "Enter", backspace: "Backspace",
                insert: "Insert", "delete": "Delete", home: "Home", end: "End",
                pageup: "PageUp", pagedown: "PageDown",
                arrowleft: "Left", arrowup: "Up", arrowright: "Right", arrowdown: "Down",
                printscreen: "PrintScreen", pause: "Pause", scrolllock: "ScrollLock",
                num0: "Num0", num1: "Num1", num2: "Num2", num3: "Num3", num4: "Num4",
                num5: "Num5", num6: "Num6", num7: "Num7", num8: "Num8", num9: "Num9"
              };
              var shortcutCode = {
                Space: "Space", Tab: "Tab", Enter: "Enter", NumpadEnter: "Enter", Backspace: "Backspace",
                Insert: "Insert", "Delete": "Delete", Home: "Home", End: "End",
                PageUp: "PageUp", PageDown: "PageDown",
                ArrowLeft: "Left", ArrowUp: "Up", ArrowRight: "Right", ArrowDown: "Down",
                PrintScreen: "PrintScreen", Pause: "Pause", ScrollLock: "ScrollLock",
                Semicolon: ";", Equal: "=", Comma: ",", Minus: "-", Period: ".", Slash: "/",
                Backquote: "`", BracketLeft: "[", Backslash: "\\", BracketRight: "]", Quote: "'"
              };
              for (var ci = 0; ci < 26; ci++) {
                var letter = String.fromCharCode(65 + ci);
                shortcutCode["Key" + letter] = letter;
              }
              for (var di = 0; di < 10; di++) {
                shortcutCode["Digit" + di] = String(di);
                shortcutCode["Numpad" + di] = "Num" + di;
              }
              for (var fi = 1; fi <= 24; fi++) shortcutCode["F" + fi] = "F" + fi;
              function shortcutKeyName(token) {
                if (!token) return null;
                if (token.length === 1) {
                  var up = token.toUpperCase();
                  if ((up >= "A" && up <= "Z") || (up >= "0" && up <= "9")) return up;
                  return shortcutPunct.indexOf(token) >= 0 ? token : null;
                }
                var lower = token.toLowerCase();
                if (shortcutNamed[lower]) return shortcutNamed[lower];
                var fn = /^f([1-9]|1\d|2[0-4])$/i.exec(token);
                return fn ? "F" + fn[1] : null;
              }
              function parseErpShortcut(text) {
                if (typeof text !== "string") return null;
                var parts = text.split("+").map(function (p) { return p.trim(); }).filter(function (p) { return !!p; });
                if (parts.length < 2) return null;
                var mods = { ctrl: false, alt: false, shift: false, win: false, key: null };
                for (var i = 0; i < parts.length - 1; i++) {
                  var mod = parts[i].toLowerCase();
                  if (mod === "ctrl" || mod === "control") mods.ctrl = true;
                  else if (mod === "alt") mods.alt = true;
                  else if (mod === "shift") mods.shift = true;
                  else if (mod === "win" || mod === "windows") mods.win = true;
                  else return null;
                }
                mods.key = shortcutKeyName(parts[parts.length - 1]);
                if (!mods.key || !(mods.ctrl || mods.alt || mods.win)) return null;
                return mods;
              }
              function shortcutKeyFromEvent(e) {
                var code = typeof e.code === "string" ? e.code : "";
                if (code.indexOf("Numpad") === 0 && shortcutCode[code]) return shortcutCode[code];
                var raw = typeof e.key === "string" ? e.key : "";
                if (raw.length === 1) {
                  var up = raw.toUpperCase();
                  if ((up >= "A" && up <= "Z") || (up >= "0" && up <= "9")) return up;
                  if (shortcutPunct.indexOf(raw) >= 0) return raw;
                }
                if (shortcutCode[code]) return shortcutCode[code];
                if (!raw) return null;
                var lower = raw.toLowerCase();
                if (shortcutNamed[lower]) return shortcutNamed[lower];
                var fn = /^f([1-9]|1\d|2[0-4])$/i.exec(raw);
                return fn ? "F" + fn[1] : null;
              }
              function shortcutEditable(t) {
                if (!t || !t.tagName) return false;
                if (t.isContentEditable) return true;
                if (t.closest && t.closest('[contenteditable="true"], [contenteditable=""], [contenteditable="plaintext-only"]')) return true;
                if (t.tagName === "TEXTAREA") return true;
                if (t.tagName === "INPUT") {
                  var type = (t.getAttribute("type") || "text").toLowerCase();
                  return ["button", "checkbox", "color", "file", "hidden", "image", "radio", "range", "reset", "submit"].indexOf(type) < 0;
                }
                return false;
              }
              function erpShortcutAction(e) {
                if (!e || e.defaultPrevented || e.isComposing) return null;
                var key = shortcutKeyFromEvent(e);
                if (!key) return null;
                var map = window.__bkcadErpShortcuts || {};
                for (var action in map) {
                  if (!Object.prototype.hasOwnProperty.call(map, action)) continue;
                  var g = parseErpShortcut(map[action]);
                  if (g && g.ctrl === !!e.ctrlKey && g.alt === !!e.altKey &&
                      g.shift === !!e.shiftKey && g.win === !!e.metaKey && g.key === key) return action;
                }
                return null;
              }
              if (!window.__bkcadErpShortcutHandler) {
                window.__bkcadErpShortcutHandler = true;
                window.addEventListener("keydown", function (e) {
                  var action = erpShortcutAction(e);
                  if (!action) return;
                  if (action === "undo" || action === "redo") {
                    if (!shortcutEditable(e.target)) return;
                    e.preventDefault();
                    try { document.execCommand(action, false, null); } catch (err) { }
                    return;
                  }
                  if (action === "save") e.preventDefault();
                });
              }
            })();
            """;
    }

    private async Task EnsureStartedAsync()
    {
        if (_started || _starting) return;
        if (!RequireAccount()) return;
        _starting = true;
        try
        {
            try
            {
                var dataDir = Path.Combine(AppStore.Dir, "erp-webview");
                Directory.CreateDirectory(dataDir);
                var env = await SharedEnvironmentAsync(dataDir);
                if (IsDisposed) return;
                await _webView.EnsureCoreWebView2Async(env);
                if (IsDisposed) return;
                if (_webView.CoreWebView2 is not { } core) return;
                _fallback.Visible = false;
                _webView.Visible = true;
                LayoutChrome();
                var settings = core.Settings;
                settings.AreDefaultContextMenusEnabled = true;
                settings.AreDevToolsEnabled = false;
                settings.AreBrowserAcceleratorKeysEnabled = true;
                settings.IsStatusBarEnabled = false;
                settings.IsZoomControlEnabled = false;
                settings.IsBuiltInErrorPageEnabled = true;
                settings.IsPasswordAutosaveEnabled = false;
                settings.IsGeneralAutofillEnabled = false;
                settings.AreHostObjectsAllowed = false;
                core.WebMessageReceived += OnWebMessageReceived;
                core.NewWindowRequested += OnNewWindowRequested;
                core.NavigationCompleted += OnNavigationCompleted;
                await core.AddScriptToExecuteOnDocumentCreatedAsync(HostScript());
                if (IsDisposed) return;
                ApplyTheme(_theme);
                core.Navigate(EntryUrl);
                _started = true;
            }
            catch (WebView2RuntimeNotFoundException)
            {
                AppLog.Error("ERP workspace unavailable: WebView2 runtime not found.");
                ShowFallback(() => Loc.T(
                    "The Microsoft Edge WebView2 runtime is not installed. Install it from https://aka.ms/webview2 to use the ERP workspace."));
            }
            catch (Exception ex)
            {
                AppLog.Error("ERP workspace failed to start.", ex);
                ShowFallback(() => Loc.F("The ERP workspace could not start. {0}", ex.Message));
            }
        }
        finally
        {
            _starting = false;
        }
    }

    private void ShowFallback(Func<string> text)
    {
        _fallbackText = text;
        var theme = ThemeManager.Active;
        _webView.Visible = false;
        _fallback.Text = text();
        _fallback.Font = ChromeStyle.Ui(13);
        _fallback.BackColor = theme.BgApp;
        _fallback.ForeColor = theme.FgMuted;
        _fallback.Visible = true;
        _fallback.BringToFront();
        LayoutChrome();
    }

    // Bridge -----------------------------------------------------------------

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
            AppLog.Warn("ERP: malformed message from the page was ignored.", ex);
            return;
        }
        if (root.ValueKind != JsonValueKind.Object) return;
        if (!root.TryGetProperty("nonce", out var nonceEl) || nonceEl.ValueKind != JsonValueKind.String ||
            !string.Equals(nonceEl.GetString(), _bridgeNonce, StringComparison.Ordinal))
            return;
        if (!root.TryGetProperty("type", out var typeEl) || typeEl.ValueKind != JsonValueKind.String) return;
        switch (typeEl.GetString())
        {
            case "bkcad.erp.session":
            {
                var username = ReadString(root, "username");
                var token = ReadString(root, "accessToken");
                var remember = !root.TryGetProperty("remember", out var rem) || rem.ValueKind != JsonValueKind.False;
                string? profile = root.TryGetProperty("profile", out var profileEl) &&
                                  profileEl.ValueKind == JsonValueKind.Object &&
                                  profileEl.GetRawText().Length <= 65536
                    ? profileEl.GetRawText()
                    : null;
                _ = Task.Run(() => RoamService.Shared.HandleErpSessionAsync(username, token, remember, profile));
                _ = PushErpThemeAsync();
                break;
            }
            case "bkcad.erp.clear":
                _ = Task.Run(() => RoamService.Shared.HandleErpSessionClearedAsync());
                break;
            case "bkcad.erp.restoreRequest":
                ReplyHostSession(root);
                break;
            case "bkcad.erp.themePicked":
            {
                if (!root.TryGetProperty("theme", out var themeEl) || themeEl.ValueKind != JsonValueKind.Number ||
                    !themeEl.TryGetInt32(out var picked) || !Enum.IsDefined(typeof(ErpTheme), picked))
                    break;
                var current = _erpTheme.Normalized();
                // The page picked a colour inside BkCad: keep it by stopping the app-theme follow.
                if (current.FollowAppTheme)
                    ErpThemeStore.Save(new ErpThemeSettings(false, current.LightTheme, current.DarkTheme));
                break;
            }
        }
    }

    private void ReplyHostSession(JsonElement root)
    {
        if (_webView.CoreWebView2 is not { } core) return;
        if (!root.TryGetProperty("id", out var idEl) || idEl.ValueKind != JsonValueKind.Number) return;
        var session = RoamService.Shared.HostSession();
        var reply = JsonSerializer.Serialize(new
        {
            type = "bkcad.erp.hostSession",
            nonce = _bridgeNonce,
            id = idEl.GetInt64(),
            session = session == null ? null : new
            {
                username = session.Username,
                accessToken = session.AccessToken,
                remember = session.Remember,
                profileJson = session.ProfileJson,
            },
        });
        try
        {
            core.PostWebMessageAsJson(reply);
        }
        catch (Exception ex)
        {
            AppLog.Warn("ERP: the desktop session could not be sent to the page.", ex);
        }
    }

    private static string ReadString(JsonElement o, string name) =>
        o.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() ?? "" : "";

    private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (!e.IsSuccess) return;
        _ = PushErpThemeAsync();
        _ = PushShortcutsAsync();
    }

    internal static bool IsInternalHost(Uri uri)
    {
        var host = uri.Host;
        return string.Equals(host, "bkerp.cn", StringComparison.OrdinalIgnoreCase) ||
               host.EndsWith(".bkerp.cn", StringComparison.OrdinalIgnoreCase);
    }

    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri)) return;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return;
        try
        {
            if (IsInternalHost(uri)) ErpPopupWindow.Show(FindForm(), uri.AbsoluteUri);
            else AppInfo.OpenUrl(uri.AbsoluteUri);
        }
        catch (Exception ex)
        {
            AppLog.Warn("ERP: could not open a new window; falling back to the browser.", ex);
            AppInfo.OpenUrl(uri.AbsoluteUri);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) ErpThemeStore.Changed -= OnErpThemePreferenceChanged;
        base.Dispose(disposing);
    }
}
