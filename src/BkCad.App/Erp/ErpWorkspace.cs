// ERP workspace: opens the company ERP web app in WebView2 like a browser tab.
// The web app reports its session (remembered or process-only) and profile through
// the window.__bkcadErpSession bridge injected below; the roaming service picks it
// up, so BkCad never asks for the ERP password itself. A process-only session is
// handed back to the page through window.__bkcadErpRestoreSession while BkCad runs.

using System.Globalization;
using System.Text.Json;
using BkCad.App.Chrome;
using BkCad.App.Pdf;
using BkCad.App.Roam;
using BkCad.Editor;
using Microsoft.Web.WebView2.Core;

namespace BkCad.App.Erp;

internal sealed class ErpWorkspace : Panel
{
    private const string DefaultStartUrl = "https://bkerp.cn/";

    private readonly string _bridgeNonce = Guid.NewGuid().ToString("N");
    private PdfWebView _webView;
    private readonly Label _fallback;
    private Func<string>? _fallbackText;
    private ThemeMode _theme = ThemeMode.System;
    private ErpThemeSettings _erpTheme;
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

    public ErpWorkspace()
    {
        _erpTheme = ErpThemeStore.Load();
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

    /// <summary>Shows and focuses the ERP page, starting WebView2 on first use.</summary>
    public void Activate()
    {
        LayoutChrome();
        _ = EnsureStartedAsync();
        if (_webView.CoreWebView2 != null) _webView.Focus();
    }

    public void Reload()
    {
        if (_webView.CoreWebView2 != null) _webView.CoreWebView2.Reload();
        else _ = EnsureStartedAsync();
    }

    public void GoHome()
    {
        if (_webView.CoreWebView2 != null) _webView.CoreWebView2.Navigate(StartUrl);
        else _ = EnsureStartedAsync();
    }

    /// <summary>Opens the current ERP page (or the start page) in the system browser.</summary>
    public void OpenExternal()
    {
        var url = _webView.CoreWebView2?.Source;
        AppInfo.OpenUrl(string.IsNullOrWhiteSpace(url) ? StartUrl : url);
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

    private string HostScript()
    {
        var nonce = JsonSerializer.Serialize(_bridgeNonce);
        return $$"""
            (function () {
              var nonce = {{nonce}};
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
            })();
            """;
    }

    private async Task EnsureStartedAsync()
    {
        if (_started || _starting) return;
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
                core.Navigate(StartUrl);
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
        if (e.IsSuccess) _ = PushErpThemeAsync();
    }

    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri)) return;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return;
        var host = uri.Host;
        var internalHost = string.Equals(host, "bkerp.cn", StringComparison.OrdinalIgnoreCase) ||
                           host.EndsWith(".bkerp.cn", StringComparison.OrdinalIgnoreCase);
        if (internalHost) _webView.CoreWebView2?.Navigate(uri.AbsoluteUri);
        else AppInfo.OpenUrl(uri.AbsoluteUri);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) ErpThemeStore.Changed -= OnErpThemePreferenceChanged;
        base.Dispose(disposing);
    }
}
