// The mailbox account manager dialog: a shell around MailAccountsPanel for the
// Mail workspace's account settings command and the page's account dialog.

using BkCad.App.Chrome;

namespace BkCad.App.Mail;

internal sealed record MailAccountsDialogResult(MailAccountBook Book, MailStorageSettings Storage);

internal sealed class MailAccountsDialog : ShellDialog
{
    private readonly MailAccountsPanel _panel;

    /// <summary>The accounts and storage chosen on OK, or null when the dialog was cancelled.</summary>
    internal MailAccountsDialogResult? Saved { get; private set; }

    private MailAccountsDialog(MailAccountBook book, MailStorageSettings storage)
        : base("Mail accounts", 580)
    {
        _panel = new MailAccountsPanel(book, storage);
        Add(_panel);

        Action("Cancel", primary: false);
        Action("OK", primary: true, OnSave);
    }

    internal static MailAccountsDialogResult? Show(IWin32Window? owner, MailAccountBook book, MailStorageSettings storage)
    {
        using var dlg = new MailAccountsDialog(book, storage);
        dlg.ShowDialog(owner);
        return dlg.Saved;
    }

    private bool OnSave()
    {
        var result = _panel.TryRead(out var error);
        if (result == null)
        {
            _panel.ShowError(error);
            return false;
        }
        Saved = result;
        return true;
    }
}
