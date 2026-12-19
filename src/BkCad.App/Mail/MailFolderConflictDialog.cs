// Asks which mail storage folder to use when the cloud configuration names a
// different folder than the one already in use on this PC. The user can keep
// the local folder (optionally always, which stops the path from syncing) or
// switch to the cloud folder.

using BkCad.App.Chrome;
using BkCad.Editor;

namespace BkCad.App.Mail;

internal sealed class MailFolderConflictDialog : ShellDialog
{
    private readonly CheckBox _always;

    public bool UseCloud { get; private set; }
    public bool KeepLocalChosen { get; private set; }

    private MailFolderConflictDialog(string localFolder, string cloudFolder)
        : base("Mail storage folder", 460)
    {
        var s = ChromeStyle.Scale(this);
        var max = new Size((int)(430 * s), 0);

        var message = Dlg.Label(
            "The cloud configuration uses a different folder for local mail storage on this PC. Choose which folder to use.");
        message.MaximumSize = max;
        Add(message);

        var local = Dlg.Label(Loc.F("This PC: {0}", localFolder), mono: true);
        local.MaximumSize = max;
        local.Margin = new Padding(0, 10, 0, 0);
        Add(local);

        var cloud = Dlg.Label(Loc.F("Cloud: {0}", cloudFolder), mono: true);
        cloud.MaximumSize = max;
        cloud.Margin = new Padding(0, 2, 0, 0);
        Add(cloud);

        _always = Dlg.Check("Always keep the local folder path", false);
        _always.Margin = new Padding(0, 10, 0, 0);
        Add(_always);

        Action("Use cloud folder", primary: false, () =>
        {
            UseCloud = true;
            KeepLocalChosen = false;
            return true;
        });
        Action("Keep local folder", primary: true, () =>
        {
            KeepLocalChosen = true;
            UseCloud = false;
            return true;
        });
    }

    /// <summary>True to switch to the cloud folder; false keeps the local folder.</summary>
    internal static bool Show(IWin32Window? owner, string localFolder, string cloudFolder, out bool alwaysKeepLocal)
    {
        using var dlg = new MailFolderConflictDialog(localFolder, cloudFolder);
        dlg.ShowDialog(owner);
        alwaysKeepLocal = dlg.KeepLocalChosen && dlg._always.Checked;
        return dlg.UseCloud;
    }
}
