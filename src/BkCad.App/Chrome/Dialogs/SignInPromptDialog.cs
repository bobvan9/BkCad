// Prompt for the entry points that need the BkCad account. They used to fail
// silently (the translate window simply did not open, the tray entries were
// greyed out with a hover hint), which reads like a broken app: the prompt says
// what the feature needs and offers the sign-in in place, so the caller can
// carry on with what the user asked for once the session exists.

using BkCad.Editor;

namespace BkCad.App.Chrome;

internal sealed class SignInPromptDialog : ShellDialog
{
    private bool _accepted;

    private SignInPromptDialog(string message) : base("Sign in to BkCad", 430)
    {
        var s = ChromeStyle.Scale(this);
        var max = new Size((int)(400 * s), 0);

        var headline = Dlg.Label(message, bold: true);
        headline.MaximumSize = max;
        Add(headline);

        var detail = Dlg.Label(
            "ERP, translation and configuration roaming need the BkCad account. Drawing, PDF, pictures and mail keep working without it.",
            muted: true);
        detail.MaximumSize = max;
        detail.Margin = new Padding(0, 8, 0, 0);
        Add(detail);

        var cancel = Action("Not now", primary: false);
        CancelButton = cancel;
        Footer("Sign in", Accept, primary: true);
    }

    private void Accept()
    {
        _accepted = true;
        DialogResult = DialogResult.OK;
        Close();
    }

    /// <summary>Asks whether to sign in now; true means the user wants the sign-in dialog.</summary>
    internal static bool Show(IWin32Window? owner, string message)
    {
        using var dlg = new SignInPromptDialog(message);
        if (owner == null) dlg.ShowDialog();
        else dlg.ShowDialog(owner);
        return dlg._accepted;
    }
}
