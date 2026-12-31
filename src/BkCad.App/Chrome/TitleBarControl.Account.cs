// Title bar, account menu: the chip on the right of the bar shows who is signed
// in; clicking it offers to switch the ERP account or to sign out. Signing in and
// out both happen in the app - the ERP workspace only follows the session.

using BkCad.App.Account;
using BkCad.App.Roam;
using BkCad.Editor;

namespace BkCad.App.Chrome;

internal sealed partial class TitleBarControl
{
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

