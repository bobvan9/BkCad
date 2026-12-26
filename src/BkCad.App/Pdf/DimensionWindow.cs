// Standalone window for confirming recognized dimensions: it hosts the shared confirmation page
// full-window so the drawing preview can be resized and maximized. The page reads its snapshot
// through the PDF transfer bridge, saves through the native save dialog, and closes on request.

using System.Text.Json;
using System.Text.Json.Nodes;
using BkCad.App.Chrome;
using BkCad.App.Translate;
using BkCad.Editor;
using Microsoft.Web.WebView2.Core;
using AppThemeMode = BkCad.App.Chrome.ThemeMode;

namespace BkCad.App.Pdf;

internal sealed class DimensionWindow : Form
{
    private readonly Form? _owner;
    private readonly string _token;
    private readonly string _url;
    private readonly PdfWebView _webView;
    private readonly Label _fallback;
    private readonly PdfSaveHost _saveHost;
    private AppThemeMode _theme = ThemeManager.Mode;
    private bool _started;

    private DimensionWindow(Form? owner, string token)
    {
        _owner = owner;
        _token = token;
        _url = $"https://{PdfWorkspace.VirtualHost}/dimension.html?token={Uri.EscapeDataString(token)}";
        Text = Loc.T("Confirm recognized dimensions");
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = true;
        MinimizeBox = true;
        StartPosition = FormStartPosition.Manual;
        var area = (owner != null ? Screen.FromControl(owner) : Screen.PrimaryScreen).WorkingArea;
        var minWidth = Math.Min(area.Width, Math.Max(860, area.Width / 2));
        var minHeight = Math.Min(area.Height, Math.Max(560, area.Height / 2));
        MinimumSize = new Size(minWidth, minHeight);
        var width = Math.Min(area.Width, Math.Max(minWidth, (int)(area.Width * 0.92)));
        var height = Math.Min(area.Height, Math.Max(minHeight, (int)(area.Height * 0.92)));
        Size = new Size(width, height);
        Location = new Point(area.Left + (area.Width - width) / 2, area.Top + (area.Height - height) / 2);
        var theme = ModuleTheme.Ui(ModuleKind.Pdf);
        BackColor = theme.BgApp;
        if (owner?.Icon is { } icon) Icon = icon;
        _webView = new PdfWebView { Dock = DockStyle.Fill, DefaultBackgroundColor = theme.BgApp };
        _fallback = new Label
        {
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleCenter,
            Visible = false,
            Padding = new Padding(32),
        };
        Controls.Add(_webView);
        Controls.Add(_fallback);
        _saveHost = new PdfSaveHost(() => this);
        ThemeManager.Changed += OnThemeChanged;
        ApplyTheme(ThemeManager.Mode);
        Shown += async (_, _) => await StartAsync();
    }

    public static void Open(Form? owner, string token)
    {
        var window = new DimensionWindow(owner, token);
        try
        {
            if (owner != null) window.Show(owner);
            else window.Show();
        }
        catch
        {
            window.Dispose();
            throw;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        NativeTheme.TitleBar(Handle, ThemeManager.Active.IsDark);
    }

    private void OnThemeChanged()
    {
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(() => ApplyTheme(ThemeManager.Mode)); }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or OperationCanceledException)
            {
                // The window is already closing.
            }
            return;
        }
        ApplyTheme(ThemeManager.Mode);
    }

    private void ApplyTheme(AppThemeMode mode)
    {
        _theme = mode;
        if (IsDisposed) return;
        var theme = ModuleTheme.Ui(ModuleKind.Pdf);
        BackColor = theme.BgApp;
        _fallback.BackColor = theme.BgApp;
        _fallback.ForeColor = theme.FgMuted;
        _webView.DefaultBackgroundColor = theme.BgApp;
        if (IsHandleCreated) NativeTheme.TitleBar(Handle, theme.IsDark);
        if (_webView.CoreWebView2 is not { } core) return;
        core.Profile.PreferredColorScheme = mode switch
        {
            AppThemeMode.Light => CoreWebView2PreferredColorScheme.Light,
            AppThemeMode.Dark => CoreWebView2PreferredColorScheme.Dark,
            _ => CoreWebView2PreferredColorScheme.Auto,
        };
    }

    private async Task StartAsync()
    {
        if (_started || IsDisposed) return;
        _started = true;
        var assets = Path.Combine(AppContext.BaseDirectory, "pdf-app");
        if (!File.Exists(Path.Combine(assets, "dimension.html")))
        {
            AppLog.Error("Dimension window unavailable: pdf-app/dimension.html is missing.");
            ShowFallback(Loc.T("The dimension window component is missing. Reinstall BkCad to restore it."));
            return;
        }
        try
        {
            var dataDir = Path.Combine(AppStore.Dir, "pdf-webview");
            Directory.CreateDirectory(dataDir);
            var env = await PdfWorkspace.SharedEnvironmentAsync(dataDir);
            if (IsDisposed) return;
            await _webView.EnsureCoreWebView2Async(env);
            if (IsDisposed) return;
            var core = _webView.CoreWebView2;
            if (core == null)
            {
                ShowFallback(Loc.T("The dimension window could not be loaded."));
                return;
            }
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
            core.SetVirtualHostNameToFolderMapping(PdfWorkspace.VirtualHost, assets,
                CoreWebView2HostResourceAccessKind.Allow);
            core.WebMessageReceived += OnWebMessageReceived;
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.DocumentTitleChanged += OnDocumentTitleChanged;
            core.NavigationCompleted += OnNavigationCompleted;
            ApplyTheme(_theme);
            core.Navigate(_url);
            _webView.Focus();
        }
        catch (WebView2RuntimeNotFoundException)
        {
            AppLog.Error("Dimension window unavailable: WebView2 runtime not found.");
            ShowFallback(Loc.T(
                "The Microsoft Edge WebView2 runtime is not installed. Install it from https://aka.ms/webview2 to use PDF files."));
        }
        catch (Exception ex)
        {
            AppLog.Error("Dimension window failed to start.", ex);
            ShowFallback(Loc.F("The dimension window could not start. {0}", ex.Message));
        }
    }

    private void ShowFallback(string message)
    {
        if (IsDisposed) return;
        var theme = ModuleTheme.Ui(ModuleKind.Pdf);
        _webView.Visible = false;
        _fallback.Text = message;
        _fallback.Font = ChromeStyle.Ui(13);
        _fallback.BackColor = theme.BgApp;
        _fallback.ForeColor = theme.FgMuted;
        _fallback.Visible = true;
    }

    private void OnDocumentTitleChanged(object? sender, object e)
    {
        if (IsDisposed) return;
        var title = _webView.CoreWebView2?.DocumentTitle;
        if (string.IsNullOrWhiteSpace(title)) return;
        if (title.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            title.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return;
        Text = title.Length > 100 ? title[..100] : title;
    }

    private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (IsDisposed || e.IsSuccess) return;
        AppLog.Warn($"Dimension window navigation failed: {e.WebErrorStatus}");
        ShowFallback(Loc.T("The dimension window could not be loaded."));
    }

    // Bridge -----------------------------------------------------------------

    private void ReplyOk(string idRaw, object? result) =>
        PostRaw($"{{\"id\":{idRaw},\"ok\":true,\"result\":{JsonSerializer.Serialize(result)}}}");

    private void ReplyError(string idRaw, string error) =>
        PostRaw($"{{\"id\":{idRaw},\"ok\":false,\"error\":{JsonSerializer.Serialize(error)}}}");

    private void PostRaw(string json)
    {
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(() => PostRaw(json)); }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or OperationCanceledException)
            {
                // The window is closing; there is nobody left to answer.
            }
            return;
        }
        _webView.CoreWebView2?.PostWebMessageAsJson(json);
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (IsDisposed) return;
        JsonElement root;
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            root = doc.RootElement.Clone();
        }
        catch (JsonException ex)
        {
            AppLog.Warn("Dimension window: malformed message from the page was ignored.", ex);
            return;
        }
        if (root.ValueKind != JsonValueKind.Object) return;
        if (!root.TryGetProperty("type", out var typeEl) || typeEl.ValueKind != JsonValueKind.String) return;
        var type = typeEl.GetString();
        if (!root.TryGetProperty("id", out var idEl))
        {
            OnNotification(type, root);
            return;
        }
        _ = HandleRequestAsync(idEl.GetRawText(), type ?? "", root);
    }

    private void OnNotification(string? type, JsonElement message)
    {
        if (type == "window-close")
        {
            CloseFromPage();
        }
        else if (type == "window-toast")
        {
            var text = PdfWorkspace.ReadString(message, "message");
            if (text.Length > 0) ShowOwnerToast(text);
        }
    }

    private void CloseFromPage()
    {
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(Close); }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or OperationCanceledException)
            {
                // The window is already closing.
            }
            return;
        }
        Close();
    }

    private void ShowOwnerToast(string text)
    {
        if (_owner is not MainForm main || main.IsDisposed) return;
        void Show()
        {
            if (!main.IsDisposed) main.Toast(text);
        }
        if (main.InvokeRequired)
        {
            try { main.BeginInvoke(Show); }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or OperationCanceledException)
            {
                // The owner is closing.
            }
            return;
        }
        Show();
    }

    private bool IsToken(string token) => string.Equals(token, _token, StringComparison.Ordinal);

    private async Task HandleRequestAsync(string idRaw, string type, JsonElement p)
    {
        try
        {
            switch (type)
            {
                case "transfer-import-info":
                {
                    var token = PdfWorkspace.ReadString(p, "token");
                    if (!IsToken(token) || !PdfTransfers.TryGet(token, out var transfer) || transfer == null)
                        throw new InvalidOperationException(Loc.T("The PDF transfer is no longer active."));
                    ReplyOk(idRaw, new Dictionary<string, object?>
                    {
                        ["meta"] = JsonNode.Parse(transfer.MetaJson),
                        ["lengths"] = transfer.Lengths,
                    });
                    break;
                }
                case "transfer-import-chunk":
                {
                    var token = PdfWorkspace.ReadString(p, "token");
                    if (!IsToken(token) || !PdfTransfers.TryGet(token, out var transfer) || transfer == null)
                        throw new InvalidOperationException(Loc.T("The PDF transfer is no longer active."));
                    var offset = PdfWorkspace.ReadLong(p, "offset");
                    var length = (int)Math.Clamp(PdfWorkspace.ReadLong(p, "length", 512 * 1024), 1, 4 * 1024 * 1024);
                    ReplyOk(idRaw, transfer.ReadChunk(offset, length));
                    break;
                }
                case "transfer-import-result":
                {
                    var token = PdfWorkspace.ReadString(p, "token");
                    var ok = PdfWorkspace.ReadBool(p, "ok");
                    var error = PdfWorkspace.ReadString(p, "error");
                    if (IsToken(token))
                    {
                        PdfTransfers.Release(token);
                        if (!ok) AppLog.Warn($"Dimension window import failed: {error}");
                    }
                    ReplyOk(idRaw, null);
                    break;
                }
                case "save-begin":
                {
                    await Task.Yield();
                    ReplyOk(idRaw, _saveHost.Begin(PdfWorkspace.ReadString(p, "name"),
                        PdfWorkspace.ReadString(p, "path"), PdfWorkspace.ReadString(p, "source"),
                        PdfWorkspace.ReadBool(p, "ask", true), PdfWorkspace.ReadBool(p, "track", true)));
                    break;
                }
                case "save-chunk":
                    await _saveHost.WriteChunkAsync(PdfWorkspace.ReadString(p, "token"), PdfWorkspace.ReadString(p, "data"));
                    ReplyOk(idRaw, true);
                    break;
                case "save-end":
                    ReplyOk(idRaw, _saveHost.End(PdfWorkspace.ReadString(p, "token")));
                    break;
                case "save-abort":
                    _saveHost.Abort(PdfWorkspace.ReadString(p, "token"));
                    ReplyOk(idRaw, null);
                    break;
                default:
                    ReplyError(idRaw, Loc.T("Unknown request."));
                    break;
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Dimension window request {type} failed: {ex.GetType().Name}: {ex.Message}");
            ReplyError(idRaw, PdfWorkspace.DescribeError(ex));
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            ThemeManager.Changed -= OnThemeChanged;
            PdfTransfers.Release(_token);
            _saveHost.Dispose();
            _webView.Dispose();
        }
        base.Dispose(disposing);
    }
}
