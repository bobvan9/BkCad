// One mailbox account: the user's own mail address and the IMAP/SMTP servers
// it signs in to. Saving checks the sign-in first; the caller adds the account
// to MailAccountBook and MailAccountStore stores it with DPAPI.

using System.Globalization;
using BkCad.App.Chrome;
using BkCad.Editor;

namespace BkCad.App.Mail;

internal sealed class MailAccountDialog : ShellDialog
{
    private readonly TextBox _email, _name, _username, _password;
    private readonly MailAccountIconPicker _iconPicker;
    private readonly TextBox _imapHost, _imapPort, _smtpHost, _smtpPort;
    private readonly ComboBox _imapSec, _smtpSec;
    private readonly HashSet<string> _takenEmails;
    private readonly Label _message;
    private readonly Button _saveButton;
    private bool _loading, _auto, _busy;
    private bool _imapTouched, _smtpTouched;
    private bool _usernameTouched, _fillingUsername;
    private string _lastDomain = "";
    private string _imapSecValue = "ssl", _smtpSecValue = "ssl";

    /// <summary>The account that was saved and verified, or null when the dialog was cancelled.</summary>
    internal MailAccount? Saved { get; private set; }

    private MailAccountDialog(MailAccount? current, IEnumerable<string>? takenEmails)
        : base("Mail account", 560)
    {
        var c = current ?? NewAccountDefaults();
        _takenEmails = new HashSet<string>(takenEmails ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        _loading = true;

        _email = Dlg.Input(c.Email);
        _name = Dlg.Input(c.Name);
        _iconPicker = new MailAccountIconPicker(c.Icon);
        _username = Dlg.Input(current != null && !string.IsNullOrWhiteSpace(current.Username) ? current.Username : c.Email);
        _usernameTouched = current != null && !string.IsNullOrWhiteSpace(current.Username);
        _password = Dlg.Input(c.Password);
        _password.UseSystemPasswordChar = true;

        _imapHost = Dlg.Input(c.ImapHost);
        _imapPort = Dlg.Input(c.ImapPort.ToString(CultureInfo.InvariantCulture), 90);
        _imapSec = SecurityCombo(c.ImapSecurity);
        _smtpHost = Dlg.Input(c.SmtpHost);
        _smtpPort = Dlg.Input(c.SmtpPort.ToString(CultureInfo.InvariantCulture), 90);
        _smtpSec = SecurityCombo(c.SmtpSecurity);
        _imapSecValue = Dlg.SelectedValue<string>(_imapSec) ?? "ssl";
        _smtpSecValue = Dlg.SelectedValue<string>(_smtpSec) ?? "ssl";

        Add(Dlg.Section("Account",
            Dlg.Field("Email address", _email),
            Dlg.Field("Display name", _name),
            Dlg.Field("Icon", _iconPicker, "Shown at the top left of the mail window for this account."),
            Dlg.Field("Username", _username, "Must be the full email address; do not enter a custom name.", out var usernameHint),
            Dlg.Field("Password", _password)));
        usernameHint!.ForeColor = T.Warning;
        usernameHint.Font = Dlg.Font(bold: true);
        Add(Dlg.Section("Incoming mail (IMAP)",
            Dlg.Field("IMAP server", _imapHost),
            Dlg.Field("Port", _imapPort),
            Dlg.Field("Encryption", _imapSec)));
        Add(Dlg.Section("Outgoing mail (SMTP)",
            Dlg.Field("SMTP server", _smtpHost),
            Dlg.Field("Port", _smtpPort),
            Dlg.Field("Encryption", _smtpSec)));

        _message = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(520, 0),
            Margin = new Padding(0, 8, 0, 0),
            Visible = false,
        };
        Add(_message);

        if (current != null)
        {
            _imapTouched = true;
            _smtpTouched = true;
        }
        _lastDomain = MailServerGuess.Domain(c.Email);

        _email.TextChanged += (_, _) => OnEmailChanged();
        _username.TextChanged += (_, _) =>
        {
            if (!_loading && !_fillingUsername) _usernameTouched = true;
        };
        _imapHost.TextChanged += (_, _) => TouchImap();
        _imapPort.TextChanged += (_, _) => TouchImap();
        _smtpHost.TextChanged += (_, _) => TouchSmtp();
        _smtpPort.TextChanged += (_, _) => TouchSmtp();
        _imapSec.SelectedIndexChanged += (_, _) => OnImapSecurityChanged();
        _smtpSec.SelectedIndexChanged += (_, _) => OnSmtpSecurityChanged();

        _loading = false;

        Action("Cancel", primary: false);
        _saveButton = Footer("Save", OnSave, primary: true);
    }

    private static MailAccount NewAccountDefaults()
    {
        var imap = MailServerGuess.GuessImap(null);
        var smtp = MailServerGuess.GuessSmtp(null);
        return new MailAccount
        {
            ImapHost = imap.Host,
            ImapPort = imap.Port,
            ImapSecurity = imap.Security,
            SmtpHost = smtp.Host,
            SmtpPort = smtp.Port,
            SmtpSecurity = smtp.Security,
        };
    }

    private static ComboBox SecurityCombo(string? security) => Dlg.Combo(new[]
    {
        new ComboOption("ssl", "SSL/TLS"),
        new ComboOption("starttls", "STARTTLS"),
        new ComboOption("none", "None"),
    }, MailAccountStore.NormalizeSecurity(security));

    internal static MailAccount? Show(IWin32Window? owner, MailAccount? current, IEnumerable<string>? takenEmails = null)
    {
        using var dlg = new MailAccountDialog(current, takenEmails);
        dlg.ShowDialog(owner);
        return dlg.Saved;
    }

    private void OnEmailChanged()
    {
        if (_loading) return;
        if (!_usernameTouched)
        {
            _fillingUsername = true;
            try { _username.Text = _email.Text.Trim(); }
            finally { _fillingUsername = false; }
        }
        var domain = MailServerGuess.Domain(_email.Text);
        if (string.Equals(domain, _lastDomain, StringComparison.OrdinalIgnoreCase)) return;
        _lastDomain = domain;
        if (domain.Length == 0) return;
        if (!_imapTouched)
        {
            var spec = MailServerGuess.GuessImap(_email.Text);
            _auto = true;
            _imapHost.Text = spec.Host;
            _imapPort.Text = spec.Port.ToString(CultureInfo.InvariantCulture);
            SelectCombo(_imapSec, spec.Security);
            _auto = false;
            _imapSecValue = spec.Security;
        }
        if (!_smtpTouched)
        {
            var spec = MailServerGuess.GuessSmtp(_email.Text);
            _auto = true;
            _smtpHost.Text = spec.Host;
            _smtpPort.Text = spec.Port.ToString(CultureInfo.InvariantCulture);
            SelectCombo(_smtpSec, spec.Security);
            _auto = false;
            _smtpSecValue = spec.Security;
        }
    }

    private static void SelectCombo(ComboBox cb, string value)
    {
        foreach (var item in cb.Items)
        {
            if (item is ComboOption o && Equals(o.Value, value))
            {
                cb.SelectedItem = o;
                return;
            }
        }
    }

    private void TouchImap()
    {
        if (!_loading && !_auto) _imapTouched = true;
    }

    private void TouchSmtp()
    {
        if (!_loading && !_auto) _smtpTouched = true;
    }

    private void OnImapSecurityChanged()
    {
        _imapSecValue = ApplySecurityChange(_imapSec, _imapPort, _imapSecValue, true);
        if (!_loading && !_auto) _imapTouched = true;
    }

    private void OnSmtpSecurityChanged()
    {
        _smtpSecValue = ApplySecurityChange(_smtpSec, _smtpPort, _smtpSecValue, false);
        if (!_loading && !_auto) _smtpTouched = true;
    }

    private string ApplySecurityChange(ComboBox sec, TextBox port, string oldSec, bool imap)
    {
        var next = Dlg.SelectedValue<string>(sec) ?? "ssl";
        if (_loading || _auto) return next;
        var text = port.Text.Trim();
        var oldDefault = imap ? MailServerGuess.DefaultImapPort(oldSec) : MailServerGuess.DefaultSmtpPort(oldSec);
        if (text.Length == 0 || (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var currentPort) && currentPort == oldDefault))
        {
            _auto = true;
            var nextDefault = imap ? MailServerGuess.DefaultImapPort(next) : MailServerGuess.DefaultSmtpPort(next);
            port.Text = nextDefault.ToString(CultureInfo.InvariantCulture);
            _auto = false;
        }
        return next;
    }

    private MailAccount? ReadForm(out string error)
    {
        error = "";
        var email = _email.Text.Trim();
        if (email.Length == 0 || MailServerGuess.Domain(email).Length == 0)
        {
            error = Loc.T("Enter your email address.");
            return null;
        }
        if (_takenEmails.Contains(email))
        {
            error = Loc.T("An account with this email address already exists.");
            return null;
        }
        var imapHost = _imapHost.Text.Trim();
        if (imapHost.Length == 0)
        {
            error = Loc.T("Enter the IMAP server address.");
            return null;
        }
        if (!TryPort(_imapPort.Text, out var imapPort))
        {
            error = Loc.T("Port numbers must be between 1 and 65535.");
            return null;
        }
        var smtpHost = _smtpHost.Text.Trim();
        if (!TryPort(_smtpPort.Text, out var smtpPort))
        {
            error = Loc.T("Port numbers must be between 1 and 65535.");
            return null;
        }
        return new MailAccount
        {
            Email = email,
            Name = _name.Text.Trim(),
            Username = _username.Text.Trim(),
            Password = _password.Text,
            ImapHost = imapHost,
            ImapPort = imapPort,
            ImapSecurity = Dlg.SelectedValue<string>(_imapSec) ?? "ssl",
            SmtpHost = smtpHost,
            SmtpPort = smtpPort,
            SmtpSecurity = Dlg.SelectedValue<string>(_smtpSec) ?? "ssl",
            Icon = _iconPicker.Value,
        };
    }

    private static bool TryPort(string text, out int port) =>
        int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out port) && port is >= 1 and <= 65535;

    private void ShowMessage(string text, bool danger)
    {
        _message.Text = text;
        _message.ForeColor = danger ? T.Danger : T.FgMuted;
        _message.Visible = text.Length > 0;
    }

    private async void OnSave()
    {
        if (_busy) return;
        var account = ReadForm(out var error);
        if (account == null)
        {
            ShowMessage(error, danger: true);
            return;
        }
        _busy = true;
        _saveButton.Enabled = false;
        ShowMessage(Loc.T("Testing connection..."), danger: false);
        try
        {
            await Task.Run(async () =>
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25));
                await ImapMailBackend.VerifyAsync(account, cts.Token).ConfigureAwait(false);
            });
            Saved = account;
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (Exception ex)
        {
            ShowMessage(MailErrors.Describe(ex), danger: true);
        }
        finally
        {
            _busy = false;
            if (!IsDisposed) _saveButton.Enabled = true;
        }
    }
}
