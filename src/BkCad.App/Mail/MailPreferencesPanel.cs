// Mail display, reading and writing options, shown on the Options dialog's
// Email page. They are stored on this PC by MailPreferencesStore and handed
// to the bundled mail app in its boot script, replacing its gear menu.

using BkCad.App.Chrome;
using BkCad.Editor;

namespace BkCad.App.Mail;

internal sealed class MailPreferencesPanel : TableLayoutPanel
{
    private readonly ComboBox _density, _undoSend;
    private readonly CheckBox _conversation, _autoAdvance;
    private readonly TextBox _signature;
    private readonly MailPreferences _initial;

    public MailPreferencesPanel(MailPreferences preferences, int hintWidth = 380)
    {
        _initial = preferences.Clone().Normalized();
        ColumnCount = 1;
        RowCount = 0;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Dock = DockStyle.Top;
        Margin = new Padding(0);
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        _density = Dlg.Combo(new[]
        {
            new ComboOption("default", "Default"),
            new ComboOption("compact", "Compact"),
        }, _initial.Density, 180);
        AddRow(Dlg.Section("Display",
            Dlg.Field("Density", _density, "Compact rows fit more messages on screen.", out var densityHint)));
        densityHint!.MaximumSize = new Size(hintWidth, 0);

        _conversation = Dlg.Check("Conversation view", _initial.ConversationView);
        _autoAdvance = Dlg.Check("Open the next conversation after archiving or deleting", _initial.AutoAdvance);
        AddRow(Dlg.Section("Reading", _conversation, _autoAdvance));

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
        AddRow(Dlg.Section("Writing",
            Dlg.Field("Undo send", _undoSend),
            Dlg.Field("Signature", _signature,
                "Added at the end of every new message, and above the quoted text in a reply. Leave it empty to sign nothing.",
                out var signatureHint)));
        signatureHint!.MaximumSize = new Size(hintWidth, 0);
    }

    private void AddRow(Control c)
    {
        c.Dock = DockStyle.Top;
        RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(c, 0, RowCount);
        RowCount++;
    }

    public MailPreferences Read() => new MailPreferences
    {
        Density = Dlg.SelectedValue<string>(_density) ?? "default",
        ConversationView = _conversation.Checked,
        AutoAdvance = _autoAdvance.Checked,
        UndoSendSeconds = _undoSend.SelectedItem is ComboOption o && o.Value is int seconds
            ? seconds
            : MailPreferences.DefaultUndoSendSeconds,
        Signature = _signature.Text,
    }.Normalized();

    public bool HasChanges(MailPreferences next) => !_initial.SameAs(next);
}
