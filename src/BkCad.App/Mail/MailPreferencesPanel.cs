// Mail display and writing options, shown on the Options dialog's
// Email page. They are stored on this PC by MailPreferencesStore and handed
// to the bundled mail app in its boot script, replacing its gear menu.

using System.Globalization;
using BkCad.App.Chrome;
using BkCad.Editor;

namespace BkCad.App.Mail;

internal sealed class MailPreferencesPanel : TableLayoutPanel
{
    private static readonly string[] SignatureFontLabels =
    {
        "Sans serif", "Serif", "Fixed width", "Wide", "Narrow", "Microsoft YaHei",
        "SimSun", "SimHei", "KaiTi", "FangSong", "DengXian", "Calibri",
    };

    private static readonly IReadOnlyDictionary<string, string> SignatureColorLabels = new Dictionary<string, string>
    {
        ["#1f2328"] = "Black",
        ["#5f6368"] = "Grey",
        ["#c5221f"] = "Red",
        ["#b06000"] = "Orange",
        ["#137333"] = "Green",
        ["#1967d2"] = "Blue",
        ["#8430ce"] = "Purple",
    };

    private readonly ComboBox _density, _undoSend, _signatureFont, _signatureSize, _signatureColor;
    private readonly CheckBox _trayUnreadBadge, _signatureBold, _remindRecipientFirst, _remindRecipientSecond, _remindRecipientLater,
        _remindSubjectEnabled, _remindBodyEnabled, _remindSenderAddressEnabled, _remindRecipientAddressEnabled,
        _remindEndReply, _remindEndRead, _remindEndDeleted;
    private readonly RadioButton _remindWithinMonth, _remindWithinWeek, _remindWithinThreeDays;
    private readonly TextBox _signature, _attachmentFolder, _remindSubject, _remindBody,
        _remindSenderAddress, _remindRecipientAddress, _remindReadSeconds;
    private readonly Label _message, _logoNameLabel;
    private readonly PictureBox _logoPreview;
    private readonly Button _logoRemove;
    private readonly MailPreferences _initial;
    private string _logoName, _logoType, _logoData;

    public MailPreferencesPanel(MailPreferences preferences, int hintWidth = 380, bool cards = false)
    {
        _initial = preferences.Clone().Normalized();
        _logoName = _initial.SignatureLogoName;
        _logoType = _initial.SignatureLogoType;
        _logoData = _initial.SignatureLogoData;
        ColumnCount = 1;
        RowCount = 0;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Dock = DockStyle.Top;
        Margin = new Padding(0);
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var resolvedHintWidth = cards ? SettingsUi.FieldHintWidth : hintWidth;
        TableLayoutPanel Group(string title, params Control[] children) =>
            cards ? SettingsUi.Card(title, children) : Dlg.Section(title, children);

        TableLayoutPanel MakeField(string label, Control ctl, string? hint, out Label? hintLabel,
            bool fill = true, CheckBox? toggle = null) =>
            cards
                ? SettingsUi.Field(label, ctl, hint, out hintLabel, fill: fill, toggle: toggle)
                : Dlg.Field(label, ctl, hint, out hintLabel, toggle: toggle);

        var comboWidth = cards ? 220 : 180;
        _density = Dlg.Combo(new[]
        {
            new ComboOption("default", "Default"),
            new ComboOption("compact", "Compact"),
        }, _initial.Density, comboWidth);
        _trayUnreadBadge = Dlg.Check("Show unread count on the tray icon", _initial.TrayUnreadBadge);
        _trayUnreadBadge.Margin = new Padding(0, 6, 0, 0);
        var trayUnreadHint = Dlg.Label(
            "When the Inbox has unread messages, show the count as an orange badge on the BkCad tray icon.",
            muted: true);
        trayUnreadHint.MaximumSize = new Size(resolvedHintWidth, 0);
        trayUnreadHint.Margin = new Padding(0, 0, 0, 4);
        AddRow(Group("Display",
            MakeField("Density", _density, "Compact rows fit more messages on screen.", out var densityHint, false),
            _trayUnreadBadge,
            trayUnreadHint));
        densityHint!.MaximumSize = new Size(resolvedHintWidth, 0);

        _remindRecipientFirst = Dlg.Check("I am the first recipient", _initial.RemindRecipientFirst);
        _remindRecipientFirst.Margin = new Padding(0, 4, 0, 0);
        _remindRecipientSecond = Dlg.Check("I am the second recipient", _initial.RemindRecipientSecond);
        _remindRecipientSecond.Margin = new Padding(0, 2, 0, 0);
        _remindRecipientLater = Dlg.Check("I am the third or later recipient", _initial.RemindRecipientLater);
        _remindRecipientLater.Margin = new Padding(0, 2, 12, 2);
        var recipientHint = Dlg.Label(
            "Checks your address position in the To order; Cc addresses are not counted.",
            muted: true);
        recipientHint.MaximumSize = new Size(
            cards ? SettingsUi.CardInnerWidth - 200 : Math.Max(120, hintWidth - 180), 0);
        recipientHint.Margin = new Padding(0, 4, 0, 2);
        var recipientLaterRow = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            WrapContents = true,
            Margin = new Padding(0),
        };
        recipientLaterRow.Controls.Add(_remindRecipientLater);
        recipientLaterRow.Controls.Add(recipientHint);
        (CheckBox Toggle, TextBox Input) MakeRule(string label, string value, string placeholder, bool? enabled)
        {
            var toggle = Dlg.Check(label, enabled == true);
            var input = Dlg.Input(value);
            input.PlaceholderText = placeholder;
            input.Enabled = toggle.Checked;
            toggle.CheckedChanged += (_, _) => input.Enabled = toggle.Checked;
            return (toggle, input);
        }
        (_remindSubjectEnabled, _remindSubject) = MakeRule(
            "Subject keywords", _initial.RemindSubjectKeywords, "invoice, urgent",
            _initial.RemindSubjectKeywordsEnabled);
        (_remindBodyEnabled, _remindBody) = MakeRule(
            "Body keywords", _initial.RemindBodyKeywords, "invoice, urgent",
            _initial.RemindBodyKeywordsEnabled);
        (_remindSenderAddressEnabled, _remindSenderAddress) = MakeRule(
            "Sender address keywords", _initial.RemindSenderAddressKeywords, "name@example.com, other@example.com",
            _initial.RemindSenderAddressKeywordsEnabled);
        (_remindRecipientAddressEnabled, _remindRecipientAddress) = MakeRule(
            "Recipient address keywords", _initial.RemindRecipientAddressKeywords, "name@example.com, other@example.com",
            _initial.RemindRecipientAddressKeywordsEnabled);
        _remindEndReply = Dlg.Check("Must reply to end the reminder", _initial.RemindEndReply);
        _remindEndRead = Dlg.Check("Delayed reading", _initial.RemindEndRead);
        _remindEndDeleted = Dlg.Check("Deleted", _initial.RemindEndDeleted);
        foreach (var option in new[] { _remindEndReply, _remindEndRead, _remindEndDeleted })
            option.Margin = new Padding(0, 3, 14, 3);
        var remindEndRow = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            WrapContents = true,
            Margin = new Padding(0),
        };
        remindEndRow.Controls.Add(_remindEndReply);
        remindEndRow.Controls.Add(_remindEndRead);
        remindEndRow.Controls.Add(_remindEndDeleted);
        _remindReadSeconds = Dlg.Input(
            _initial.RemindReadSeconds.ToString(CultureInfo.InvariantCulture), 120);
        _remindReadSeconds.MaxLength = 4;
        _remindReadSeconds.TextAlign = System.Windows.Forms.HorizontalAlignment.Right;
        _remindEndRead.CheckedChanged += (_, _) => _remindReadSeconds.Enabled = _remindEndRead.Checked;
        _remindReadSeconds.Enabled = _initial.RemindEndRead;
        _remindWithinMonth = Dlg.Radio(
            "Only remind messages from the last month",
            _initial.RemindWithinDays == 30);
        _remindWithinWeek = Dlg.Radio(
            "Only remind messages from the last week",
            _initial.RemindWithinDays == 7);
        _remindWithinThreeDays = Dlg.Radio(
            "Only remind messages from the last 3 days",
            _initial.RemindWithinDays == 3);
        var remindPeriodRow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = new Padding(0),
        };
        remindPeriodRow.Controls.Add(_remindWithinMonth);
        remindPeriodRow.Controls.Add(_remindWithinWeek);
        remindPeriodRow.Controls.Add(_remindWithinThreeDays);
        var remindHint = Dlg.Label(
            "Messages that match any rule appear in the reminder banner above the mailbox until they are handled. Click a title to open the message.",
            muted: true);
        remindHint.MaximumSize = new Size(resolvedHintWidth, 0);
        remindHint.Margin = new Padding(0, 2, 0, 4);
        var reminderScopeHint = Dlg.Label(
            "These rules only apply to messages in Inbox and the 规则收件箱 folder (including its subfolders).",
            muted: true);
        reminderScopeHint.MaximumSize = new Size(resolvedHintWidth, 0);
        reminderScopeHint.Margin = new Padding(0, 0, 0, 8);
        AddRow(Group("Priority reminders",
            _remindRecipientFirst,
            _remindRecipientSecond,
            recipientLaterRow,
            MakeField("Subject keywords", _remindSubject,
                "Separate multiple keywords with commas. Matches the message subject.",
                out var subjectHint, toggle: _remindSubjectEnabled),
            MakeField("Body keywords", _remindBody,
                "Separate multiple keywords with commas. Matches the message body.",
                out var bodyHint, toggle: _remindBodyEnabled),
            MakeField("Sender address keywords", _remindSenderAddress,
                "Separate multiple addresses or keywords with commas. Matches the sender address.",
                out var senderAddressHint, toggle: _remindSenderAddressEnabled),
            MakeField("Recipient address keywords", _remindRecipientAddress,
                "Separate multiple addresses or keywords with commas. Matches the To and Cc addresses.",
                out var recipientAddressHint, toggle: _remindRecipientAddressEnabled),
            remindHint,
            reminderScopeHint,
            SettingsUi.Divider(4, 4),
            MakeField("End reminder", remindEndRow,
                "Check one or more handling methods. The reminder ends as soon as any checked method is met; unselected methods do not count.",
                out var endHandlingHint),
            MakeField("Reading time (seconds)", _remindReadSeconds,
                "When delayed reading is selected, a reminder ends after the message body has been open for this long. Default: 10 seconds.",
                out var readSecondsHint, false),
            SettingsUi.Divider(4, 4),
            MakeField("Reminder period", remindPeriodRow, null, out _, false)));
        endHandlingHint!.MaximumSize = new Size(resolvedHintWidth, 0);
        subjectHint!.MaximumSize = new Size(resolvedHintWidth, 0);
        bodyHint!.MaximumSize = new Size(resolvedHintWidth, 0);
        senderAddressHint!.MaximumSize = new Size(resolvedHintWidth, 0);
        recipientAddressHint!.MaximumSize = new Size(resolvedHintWidth, 0);
        readSecondsHint!.MaximumSize = new Size(resolvedHintWidth, 0);

        var undoOptions = new List<ComboOption> { new(0, "No undo send") };
        foreach (var seconds in MailPreferences.UndoSendChoices.Where(s => s > 0))
            undoOptions.Add(new ComboOption(seconds, Loc.F("Undo send for {0} seconds", seconds)));
        _undoSend = Dlg.Combo(undoOptions, _initial.UndoSendSeconds, comboWidth);

        _signature = Dlg.Input(_initial.Signature);
        _signature.Multiline = true;
        _signature.WordWrap = true;
        _signature.AcceptsReturn = true;
        _signature.ScrollBars = ScrollBars.Vertical;
        _signature.Height = 72;

        var fontOptions = new List<ComboOption> { new("", "Default") };
        for (var i = 0; i < MailPreferences.SignatureFonts.Count && i < SignatureFontLabels.Length; i++)
            fontOptions.Add(new ComboOption(MailPreferences.SignatureFonts[i], SignatureFontLabels[i]));
        _signatureFont = Dlg.Combo(fontOptions, _initial.SignatureFontFamily, 220);

        var sizeOptions = new List<ComboOption>();
        foreach (var size in MailPreferences.SignatureFontSizes)
            sizeOptions.Add(new ComboOption(size, size == 0 ? "Default" : Loc.F("{0} px", size)));
        _signatureSize = Dlg.Combo(sizeOptions, _initial.SignatureFontSize, cards ? 220 : 120);

        var colorOptions = new List<ComboOption> { new("", "Default") };
        foreach (var color in MailPreferences.SignatureColors)
            colorOptions.Add(new ComboOption(color,
                SignatureColorLabels.TryGetValue(color, out var colorLabel) ? colorLabel : color));
        _signatureColor = Dlg.Combo(colorOptions, _initial.SignatureColor, cards ? 220 : 160);
        _signatureBold = Dlg.Check("Bold", _initial.SignatureBold);

        _logoPreview = new PictureBox
        {
            SizeMode = PictureBoxSizeMode.Zoom,
            Width = 150,
            Height = 40,
            BorderStyle = BorderStyle.FixedSingle,
            Margin = new Padding(0, 2, 0, 4),
            BackColor = ThemeManager.Active.BgInput,
            Visible = false,
        };
        _logoNameLabel = Dlg.Label("No logo", muted: true);
        var chooseLogo = Dlg.SmallButton("Choose logo...");
        chooseLogo.Click += (_, _) => PickSignatureLogo();
        _logoRemove = Dlg.SmallButton("Remove logo");
        _logoRemove.Click += (_, _) => SetSignatureLogo("", "", "");
        var logoButtons = new TableLayoutPanel
        {
            ColumnCount = 2,
            RowCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            Margin = new Padding(0),
        };
        logoButtons.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        logoButtons.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        logoButtons.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        logoButtons.Controls.Add(chooseLogo, 0, 0);
        logoButtons.Controls.Add(_logoRemove, 1, 0);
        var logoBox = new TableLayoutPanel
        {
            ColumnCount = 1,
            RowCount = 3,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            Margin = new Padding(0),
        };
        logoBox.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (var i = 0; i < 3; i++) logoBox.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        logoBox.Controls.Add(_logoPreview, 0, 0);
        logoBox.Controls.Add(_logoNameLabel, 0, 1);
        logoBox.Controls.Add(logoButtons, 0, 2);
        SetSignatureLogo(_initial.SignatureLogoName, _initial.SignatureLogoType, _initial.SignatureLogoData);

        AddRow(Group("Writing",
            MakeField("Undo send", _undoSend, null, out _, false),
            MakeField("Signature", _signature,
                "Added at the end of every new message, and above the quoted text in a reply. The style and logo below apply to it; leave text and logo empty to sign nothing.",
                out var signatureHint),
            SettingsUi.Divider(4, 4),
            MakeField("Signature font", _signatureFont, null, out _, false),
            MakeField("Signature size", _signatureSize, null, out _, false),
            MakeField("Signature colour", _signatureColor, null, out _, false),
            MakeField("Signature bold", _signatureBold, null, out _, false),
            MakeField("Signature logo", logoBox,
                "Shown below the signature text. PNG, JPEG or GIF up to 256 KB.",
                out var logoHint, false)));
        signatureHint!.MaximumSize = new Size(resolvedHintWidth, 0);
        logoHint!.MaximumSize = new Size(resolvedHintWidth, 0);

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
        attachmentHint!.MaximumSize = new Size(resolvedHintWidth, 0);

        _message = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(cards ? SettingsUi.CardInnerWidth : hintWidth + 160, 0),
            Margin = new Padding(0, 8, 0, 0),
            Visible = false,
        };
        AddRow(_message);
    }

    private void PickSignatureLogo()
    {
        var dialog = new OpenFileDialog
        {
            Title = Loc.T("Choose a signature logo"),
            Filter = "Images|*.png;*.jpg;*.jpeg;*.gif",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK) return;
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(dialog.FileName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            ShowError(Loc.F("The logo image could not be read. {0}", ex.Message));
            return;
        }
        if (!MailPreferences.TryCreateSignatureLogo(
                dialog.FileName, bytes, out var name, out var type, out var data, out var error))
        {
            ShowError(Loc.T(error));
            return;
        }
        ClearError();
        SetSignatureLogo(name, type, data);
    }

    private void SetSignatureLogo(string name, string type, string data)
    {
        _logoName = name;
        _logoType = type;
        _logoData = data;
        _logoNameLabel.Text = data.Length == 0 ? Loc.T("No logo") : name;
        _logoRemove.Enabled = data.Length > 0;
        _logoPreview.Image?.Dispose();
        _logoPreview.Image = null;
        _logoPreview.Visible = false;
        if (data.Length > 0)
        {
            try
            {
                using var ms = new MemoryStream(Convert.FromBase64String(data));
                using var image = Image.FromStream(ms);
                _logoPreview.Image = new Bitmap(image);
                _logoPreview.Visible = true;
            }
            catch (Exception ex) when (ex is FormatException or ArgumentException or InvalidOperationException or OutOfMemoryException)
            {
                _logoPreview.Image = null;
                _logoPreview.Visible = false;
            }
        }
        Invalidate();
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
        var endReply = _remindEndReply.Checked;
        var endRead = _remindEndRead.Checked;
        var endDeleted = _remindEndDeleted.Checked;
        if (!endReply && !endRead && !endDeleted)
        {
            error = Loc.T("Select at least one way to handle a reminder: reply, delayed reading or deleted.");
            return null;
        }
        var secondsValid = int.TryParse(_remindReadSeconds.Text.Trim(), NumberStyles.None,
            CultureInfo.InvariantCulture, out var readSeconds)
            && readSeconds >= MailPreferences.MinRemindReadSeconds
            && readSeconds <= MailPreferences.MaxRemindReadSeconds;
        if (endRead && !secondsValid)
        {
            error = Loc.F("The reading time must be between {0} and {1} whole seconds.",
                MailPreferences.MinRemindReadSeconds, MailPreferences.MaxRemindReadSeconds);
            return null;
        }
        return new MailPreferences
        {
            Density = Dlg.SelectedValue<string>(_density) ?? "default",
            UndoSendSeconds = _undoSend.SelectedItem is ComboOption o && o.Value is int seconds
                ? seconds
                : MailPreferences.DefaultUndoSendSeconds,
            TrayUnreadBadge = _trayUnreadBadge.Checked,
            Signature = _signature.Text,
            SignatureFontFamily = Dlg.SelectedValue<string>(_signatureFont) ?? "",
            SignatureFontSize = Dlg.SelectedValue<int>(_signatureSize),
            SignatureColor = Dlg.SelectedValue<string>(_signatureColor) ?? "",
            SignatureBold = _signatureBold.Checked,
            SignatureLogoName = _logoName,
            SignatureLogoType = _logoType,
            SignatureLogoData = _logoData,
            AttachmentFolder = folder,
            RemindRecipientFirst = _remindRecipientFirst.Checked,
            RemindRecipientSecond = _remindRecipientSecond.Checked,
            RemindRecipientLater = _remindRecipientLater.Checked,
            RemindSubjectKeywordsEnabled = _remindSubjectEnabled.Checked,
            RemindSubjectKeywords = _remindSubject.Text,
            RemindBodyKeywordsEnabled = _remindBodyEnabled.Checked,
            RemindBodyKeywords = _remindBody.Text,
            RemindSenderAddressKeywordsEnabled = _remindSenderAddressEnabled.Checked,
            RemindSenderAddressKeywords = _remindSenderAddress.Text,
            RemindRecipientAddressKeywordsEnabled = _remindRecipientAddressEnabled.Checked,
            RemindRecipientAddressKeywords = _remindRecipientAddress.Text,
            RemindEndReply = endReply,
            RemindEndRead = endRead,
            RemindEndDeleted = endDeleted,
            RemindReadSeconds = secondsValid ? readSeconds : MailPreferences.DefaultRemindReadSeconds,
            RemindWithinDays = _remindWithinMonth.Checked ? 30
                : _remindWithinWeek.Checked ? 7
                : _remindWithinThreeDays.Checked ? 3
                : MailPreferences.DefaultRemindWithinDays,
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

    protected override void Dispose(bool disposing)
    {
        if (disposing) _logoPreview.Image?.Dispose();
        base.Dispose(disposing);
    }
}
