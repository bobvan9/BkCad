// Separate window for ERP links that call window.open (PDF previews in particular).
// It shares the ERP WebView2 environment so cookies and cached login state apply,
// while keeping the ERP page in the main workspace untouched.

using BkCad.App.Chrome;
using BkCad.App.Pdf;
using BkCad.Editor;
using Microsoft.Web.WebView2.Core;

namespace BkCad.App.Erp;

internal sealed class ErpPopupWindow : Form
{
    private readonly PdfWebView _webView;
    private readonly string _url;
    private readonly string _dataDir;
    private bool _started;

    private ErpPopupWindow(Form? owner, string url, string dataDir, Color background)
    {
        _url = url;
        _dataDir = dataDir;
        Text = "BkCad ERP";
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = owner == null ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent;
        Size = new Size(1200, 860);
        MinimumSize = new Size(640, 480);
        BackColor = background;
        if (owner?.Icon is { } icon) Icon = icon;
        _webView = new PdfWebView { Dock = DockStyle.Fill, DefaultBackgroundColor = background };
        Controls.Add(_webView);
        Shown += async (_, _) => await StartAsync();
    }

    public static void Show(Form? owner, string url)
    {
        var background = ModuleTheme.Ui(ModuleKind.Erp).BgApp;
        var window = new ErpPopupWindow(owner, url, Path.Combine(AppStore.Dir, "erp-webview"), background);
        if (owner != null) window.Show(owner);
        else window.Show();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        NativeTheme.TitleBar(Handle, ThemeManager.Active.IsDark);
    }

    private async Task StartAsync()
    {
        if (_started) return;
        _started = true;
        try
        {
            Directory.CreateDirectory(_dataDir);
            var env = await ErpWorkspace.SharedEnvironmentAsync(_dataDir);
            if (IsDisposed) return;
            await _webView.EnsureCoreWebView2Async(env);
            if (IsDisposed) return;
            if (_webView.CoreWebView2 is not { } core) return;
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
            core.NewWindowRequested += OnNewWindowRequested;
            core.DocumentTitleChanged += OnDocumentTitleChanged;
            core.Navigate(_url);
            _webView.Focus();
        }
        catch (WebView2RuntimeNotFoundException)
        {
            AppLog.Error("ERP popup unavailable: WebView2 runtime not found.");
            ShowError(Loc.T(
                "The Microsoft Edge WebView2 runtime is not installed. Install it from https://aka.ms/webview2 to open this link."));
        }
        catch (Exception ex)
        {
            AppLog.Error("ERP popup failed to start.", ex);
            ShowError(ex.Message);
        }
    }

    private void ShowError(string message)
    {
        if (IsDisposed) return;
        MessageBox.Show(this, message, "BkCad", MessageBoxButtons.OK, MessageBoxIcon.Error);
        if (!IsDisposed) Close();
    }

    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri)) return;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return;
        if (ErpWorkspace.IsInternalHost(uri) && _webView.CoreWebView2 is { } core)
            core.Navigate(uri.AbsoluteUri);
        else
            AppInfo.OpenUrl(uri.AbsoluteUri);
    }

    private void OnDocumentTitleChanged(object? sender, object e)
    {
        var title = _webView.CoreWebView2?.DocumentTitle;
        if (string.IsNullOrWhiteSpace(title)) return;
        if (title.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            title.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return;
        Text = title.Length > 80 ? title[..80] : title;
    }
}
