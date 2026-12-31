// Title bar, account menu: the chip on the right of the bar shows who is signed
// in; clicking it offers to switch the ERP account or to sign out. Signing in and
// out both happen in the app - the ERP workspace only follows the session.

using BkCad.App.Account;
using BkCad.App.Remote;
using BkCad.App.Roam;
using BkCad.Editor;

namespace BkCad.App.Chrome;

internal sealed partial class TitleBarControl
{
    /// <summary>Right-click on the account chip: options, the workspace switch and closing every other window.</summary>
    private void ShowAccountContextMenu(Region region)
    {
        Tooltips.Hide();
        var s = ChromeStyle.Scale(this);
        var p = PointToScreen(new Point((int)(region.Rect.Right * s), (int)(region.Rect.Bottom * s)));
        var items = new List<MenuItem>
        {
            new() { Label = Loc.T("Settings..."), Icon = MenuIcon.FromName("settings"), Action = _host.ShowOptions },
            new() { Separator = true },
            new()
            {
                Label = Loc.T("Workspace"), Icon = MenuIcon.FromName("app-window"),
                Submenu = WorkspaceMenuItems(),
            },
            new() { Separator = true },
            new()
            {
                Label = Loc.T("Close all"), Icon = MenuIcon.FromName("x"), Action = _host.CloseOtherWindows,
                Disabled = AppWindows.Current is not { WindowCount: > 1 },
            },
        };
        MenuPopup.ShowMenu(_host.HostForm, items, new Rectangle(p.X, p.Y, 0, 0),
            alignRight: true, theme: AppTheme.Ui());
    }

    /// <summary>The workspace switch as menu rows: one radio row per module that is switched on.</summary>
    private List<MenuItem> WorkspaceMenuItems()
    {
        var items = new List<MenuItem>();
        void Add(string label, bool active, Action click) =>
            items.Add(new MenuItem { Label = label, Checked = active, Radio = true, Action = click });

        if (AppModules.IsEnabled(AppModule.Erp)) Add("ERP", _host.ErpMode, () => _host.SetErpMode(true));
        if (AppModules.IsEnabled(AppModule.Mail)) Add("MAIL", _host.MailMode, () => _host.SetMailMode(true));
        if (AppModules.IsEnabled(AppModule.Pdf)) Add("PDF", _host.PdfMode, () => _host.SetPdfMode(true));
        if (AppModules.IsEnabled(AppModule.Pic)) Add("PIC", _host.PaintMode, () => _host.SetPaintMode(true));
        Add("2D", !_host.PdfMode && !_host.PaintMode && !_host.MailMode && !_host.ErpMode && !_host.RemoteMode,
            () =>
            {
                if (_host.PdfMode) _host.SetPdfMode(false);
                else if (_host.PaintMode) _host.SetPaintMode(false);
                else if (_host.MailMode) _host.SetMailMode(false);
                else if (_host.ErpMode) _host.SetErpMode(false);
                else if (_host.RemoteMode) _host.SetRemoteMode(false);
            });
        if (AppModules.IsEnabled(AppModule.Remote) && RemoteComponent.IsInstalled)
            Add("REMOTE", _host.RemoteMode, () => _host.SetRemoteMode(true));
        return items;
    }

    /// <summary>Click on the account chip: sign in, or switch / sign out.</summary>
    private void ShowAccountMenu()
    {
        var host = _host.HostForm;
        if (!RoamService.Shared.Connected)
        {
            if (LoginDialog.EnsureSignedIn(host)) host.Invalidate();
            return;
        }

        var point = Cursor.Position;
        var items = new List<MenuItem>
        {
            new()
            {
                Label = Loc.T("Switch account"),
                Action = () =>
                {
                    RoamService.Shared.SignOut();
                    if (LoginDialog.EnsureSignedIn(host)) host.Invalidate();
                },
            },
            new()
            {
                Label = Loc.T("Sign out"),
                Action = () =>
                {
                    RoamService.Shared.SignOut();
                    host.Invalidate();
                    _host.Toast(Loc.T("Signed out."));
                },
            },
        };
        MenuPopup.ShowMenu(host, items, new Rectangle(point.X, point.Y, 0, 0),
            alignRight: true, theme: AppTheme.Ui());
    }
}

