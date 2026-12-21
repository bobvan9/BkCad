// Mail display and writing options, shown on the Options dialog's
// Email page. They are stored on this PC by MailPreferencesStore and handed
// to the bundled mail app in its boot script, replacing its gear menu.

using BkCad.App.Chrome;
using BkCad.Editor;

namespace BkCad.App.Mail;

internal sealed class MailPreferencesPanel : TableLayoutPanel
{
    private readonly ComboBox _density, _undoSend;
    private readonly TextBox _signature, _attachmentFolder;
    private readonly Label _message;
    private readonly MailPreferences _initial;

    public MailPreferencesPanel(MailPreferences preferences, int hintWidth = 380, bool cards = false)
    {
        _initial = preferences.Clone().Normalized();
        ColumnCount = 1;
        RowCount = 0;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Dock = DockStyle.Top;
        Margin = new Padding(0);
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        TableLayoutPanel Group(string title, params Control[] children) =>
            cards ? SettingsUi.MailCard(title, children) : Dlg.Section(title, children);

        TableLayoutPanel MakeField(string label, Control ctl, string? hint, out Label? hintLabel, bool fill = true) =>
            cards
                ? SettingsUi.StackedField(label, ctl, hint, out hintLabel, hintWidth, fill)
                : Dlg.Field(label, ctl, hint, out hintLabel);

        _density = Dlg.Combo(new[]
        {
            new ComboOption("default", "Default"),
            new ComboOption("compact", "Compact"),
        }, _initial.Density, 180);
        AddRow(Group("Display",
            MakeField("Density", _density, "Compact rows fit more messages on screen.", out var densityHint, fill: !cards)));
        densityHint!.MaximumSize = new Size(hintWidth, 0);

        var undoOptions = new List<ComboOption> { new(0, "No undo send") };
        foreach (var seconds in MailPreferences.UndoSendChoices.Where(s => s > 0))
            undoOptions.Add(new ComboOption(seconds, Loc.F("Undo send for {0} seconds", seconds)));
        _undoSend = Dlg.Combo(undoOptions, _initial.UndoSendSeconds, 180);

        _signature = Dlg.Input(_initial.Signature);
        _signature.Multiline = true;
        _signature.WordWrap = true;
        _signature.AcceptsReturn = true;
        _signature.ScrollBars = ScrollBars.Vertical;
        _signature.Height = 72;
        AddRow(Group("Writing",
            MakeField("Undo send", _undoSend, null, out _, fill: !cards),
            MakeField("Signature", _signature,
                "Added at the end of every new message, and above the quoted text in a reply. Leave it empty to sign nothing.",
                out var signatureHint)));
        signatureHint!.MaximumSize = new Size(hintWidth, 0);

        _attachmentFolder = Dlg.Input(_initial.AttachmentFolder);
        var browse = Dlg.SmallButton("Browse...");
        browse.Margin = new Padding(6, 3, 0, 3);
        browse.Click += (_, _) => PickAttachmentFolder();
        var folderRow = new TableLayoutPanel
        {
            ColumnCount = 2,
            RowCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            Margin = new Padding(0),
        };
        folderRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        folderRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        folderRow.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _attachmentFolder.Dock = DockStyle.Fill;
        folderRow.Controls.Add(_attachmentFolder, 0, 0);
        folderRow.Controls.Add(browse, 1, 0);
        AddRow(Group("Attachments",
            MakeField("Attachment download folder", folderRow,
                "Downloaded attachments are saved to this folder first. Leave it empty to use the system Downloads folder.",
                out var attachmentHint)));
        attachmentHint!.MaximumSize = new Size(hintWidth, 0);

        _message = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(cards ? hintWidth : hintWidth + 160, 0),
            Margin = new Padding(0, 8, 0, 0),
            Visible = false,
        };
        AddRow(_message);
    }

    private void PickAttachmentFolder()
    {
        var initial = _attachmentFolder.Text.Trim();
        if (initial.Length > 0)
        {
            try { initial = MailStorageLayout.NormalizeFolder(initial); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                or NotSupportedException or System.Security.SecurityException) { initial = ""; }
        }
        if (initial.Length == 0 || !Directory.Exists(initial))
        {
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var downloads = profile.Length > 0 ? Path.Combine(profile, "Downloads") : "";
            initial = downloads.Length > 0 && Directory.Exists(downloads) ? downloads : AppStore.Dir;
        }
        using var folder = new FolderBrowserDialog
        {
            Description = Loc.T("Choose the folder for downloaded attachments"),
            UseDescriptionForTitle = true,
            SelectedPath = initial,
        };
        if (folder.ShowDialog(FindForm()) == DialogResult.OK && !string.IsNullOrWhiteSpace(folder.SelectedPath))
            _attachmentFolder.Text = folder.SelectedPath;
    }

    private void AddRow(Control c)
    {
        c.Dock = DockStyle.Top;
        RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(c, 0, RowCount);
        RowCount++;
    }

    /// <summary>Reads and validates the page; returns null with an error when the attachment folder cannot be used.</summary>
    public MailPreferences? TryRead(out string error)
    {
        error = "";
        var folder = _attachmentFolder.Text.Trim();
        if (folder.Length > 0 && !MailFolderPreparation.TryPrepare(folder, out folder, out var folderError))
        {
            error = Loc.F("The attachment download folder cannot be used. {0}", folderError);
            return null;
        }
        return new MailPreferences
        {
            Density = Dlg.SelectedValue<string>(_density) ?? "default",
            UndoSendSeconds = _undoSend.SelectedItem is ComboOption o && o.Value is int seconds
                ? seconds
                : MailPreferences.DefaultUndoSendSeconds,
            Signature = _signature.Text,
            AttachmentFolder = folder,
        }.Normalized();
    }

    public void ShowError(string error)
    {
        _message.Text = error;
        _message.ForeColor = ThemeManager.Active.Danger;
        _message.Visible = error.Length > 0;
    }

    public void ClearError() => ShowError("");

    public bool HasChanges(MailPreferences next) => !_initial.SameAs(next);
}
