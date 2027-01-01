// BkCad's own sign-in dialog. The account is the ERP account - the same name and
// password people use in the ERP - and the ERP API is what checks it. Signing in
// here is what makes the ERP workspace, roaming and translation available; the
// ERP page no longer asks for the password itself.

using BkCad.App.Chrome;
using BkCad.App.Roam;
using BkCad.Editor;

namespace BkCad.App.Account;

internal sealed class LoginDialog : Form
{
    private readonly TextBox _account = new();
    private readonly TextBox _password = new();
    private readonly CheckBox _remember = new();
    private readonly Label _caption;
    private readonly Label _accountLabel;
    private readonly Label _passwordLabel;
    private readonly Label _error;
    private readonly Button _ok;
    private readonly Button _cancel;

    private bool _busy;

    private LoginDialog()
    {
        var t = ThemeManager.Active;
        Text = Loc.T("Sign in to BkCad");
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        KeyPreview = true;
        BackColor = t.BgElev;
        ForeColor = t.Fg;

        _caption = new Label
        {
            Text = Loc.T("Sign in with your ERP account."),
            AutoSize = false,
            ForeColor = t.FgMuted,
            BackColor = Color.Transparent,
        };
        _accountLabel = new Label { Text = Loc.T("Account"), AutoSize = false, BackColor = Color.Transparent };
        _passwordLabel = new Label { Text = Loc.T("Password"), AutoSize = false, BackColor = Color.Transparent };
        _account.BorderStyle = BorderStyle.FixedSingle;
        _account.BackColor = t.BgInput;
        _account.ForeColor = t.Fg;
        _password.BorderStyle = BorderStyle.FixedSingle;
        _password.BackColor = t.BgInput;
        _password.ForeColor = t.Fg;
        _password.UseSystemPasswordChar = true;
        _remember.Text = Loc.T("Keep me signed in on this PC");
        _remember.AutoSize = false;
        _remember.Checked = true;
        _remember.BackColor = Color.Transparent;
        _error = new Label { Text = "", AutoSize = false, ForeColor = t.Danger, BackColor = Color.Transparent };

        _ok = new Button { Text = Loc.T("Sign in"), DialogResult = DialogResult.None };
        _cancel = new Button { Text = Loc.T("Cancel"), DialogResult = DialogResult.Cancel };
        _ok.Click += async (_, _) => await SubmitAsync().ConfigureAwait(true);
        _account.TextChanged += (_, _) => _error.Text = "";
        _password.TextChanged += (_, _) => _error.Text = "";
        _account.KeyDown += OnInputKeyDown;
        _password.KeyDown += OnInputKeyDown;

        Controls.AddRange(new Control[]
            { _caption, _accountLabel, _account, _passwordLabel, _password, _remember, _error, _ok, _cancel });
        AcceptButton = _ok;
        CancelButton = _cancel;
        _caption.Name = "caption";
        _account.Name = "account";
        _password.Name = "password";
        _remember.Name = "remember";
        _error.Name = "error";
        _ok.Name = "ok";
        _cancel.Name = "cancel";
    }

    /// <summary>Signs in when nobody is; returns true when the app has a session.</summary>
    public static bool EnsureSignedIn(IWin32Window? owner)
    {
        if (RoamService.Shared.Connected) return true;
        using var form = new LoginDialog();
        var result = owner == null ? form.ShowDialog() : form.ShowDialog(owner);
        return result == DialogResult.OK;
    }

    private void OnInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode != Keys.Escape) return;
        e.SuppressKeyPress = true;
        DialogResult = DialogResult.Cancel;
        Close();
    }

    private async Task SubmitAsync()
    {
        if (_busy) return;
        string account = _account.Text.Trim();
        string password = _password.Text;
        if (account.Length == 0)
        {
            _error.Text = Loc.T("Enter the account name.");
            _account.Focus();
            return;
        }
        if (password.Length == 0)
        {
            _error.Text = Loc.T("Enter the password.");
            _password.Focus();
            return;
        }

        SetBusy(true);
        try
        {
            var result = await RoamService.Shared.SignInAsync(account, password, _remember.Checked).ConfigureAwait(true);
            if (result.Ok)
            {
                _password.Text = "";
                DialogResult = DialogResult.OK;
                Close();
                return;
            }
            _error.Text = result.Error.Length > 0 ? result.Error : Loc.T("The account or the password is not correct.");
            _password.SelectAll();
            _password.Focus();
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
        {
            _error.Text = ex.Message;
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        _ok.Enabled = !busy;
        _cancel.Enabled = !busy;
        _account.Enabled = !busy;
        _password.Enabled = !busy;
        _ok.Text = busy ? Loc.T("Signing in...") : Loc.T("Sign in");
        UseWaitCursor = busy;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        NativeTheme.TitleBar(Handle, ThemeManager.Active.IsDark);
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        var s = ChromeStyle.Scale(this);
        int Sc(int v) => (int)(v * s);
        var w = Sc(420);
        var h = Sc(300);
        ClientSize = new Size(w, h);
        var pad = Sc(20);
        var inner = w - 2 * pad;
        _caption.SetBounds(pad, pad, inner, Sc(20));
        _accountLabel.SetBounds(pad, pad + Sc(30), inner, Sc(18));
        _account.SetBounds(pad, pad + Sc(50), inner, Sc(28));
        _passwordLabel.SetBounds(pad, pad + Sc(88), inner, Sc(18));
        _password.SetBounds(pad, pad + Sc(108), inner, Sc(28));
        _remember.SetBounds(pad, pad + Sc(146), inner, Sc(22));
        _error.SetBounds(pad, pad + Sc(176), inner, Sc(34));
        var bw = Sc(96);
        var bh = Sc(32);
        var by = h - pad - bh;
        _cancel.SetBounds(w - pad - bw, by, bw, bh);
        _ok.SetBounds(_cancel.Left - Sc(10) - bw, by, bw, bh);
        _account.Focus();
        if (_account.Text.Length == 0)
            _account.Text = "";
    }
}
