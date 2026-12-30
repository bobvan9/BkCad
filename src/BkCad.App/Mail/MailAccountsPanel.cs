// The mailbox account list and local storage settings, shared by the Mail
// workspace's account dialog and the Options dialog's Email page.

using System.Globalization;
using BkCad.App.Chrome;
using BkCad.Editor;

namespace BkCad.App.Mail;

internal sealed class MailAccountsPanel : TableLayoutPanel
{
    private readonly ListBox _list;
    private readonly Button _edit, _remove, _use;
    private readonly Label _emptyHint;
    private readonly TextBox _storageFolder, _storageLimit, _recentLimit, _syncMinutes;
    private readonly CheckBox _keepLocalFolder;
    private readonly Label _message;
    private readonly List<MailAccount> _accounts;
    private readonly MailStorageSettings _currentStorage;
    private readonly MailStorageSettings _initialStorage;
    private readonly MailAccountBook _initialBook;
    private string _activeEmail;

    public MailAccountsPanel(MailAccountBook book, MailStorageSettings storage, int hintWidth = 380, bool cards = false)
    {
        var t = ThemeManager.Active;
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

        TableLayoutPanel MakeField(string label, Control ctl, string? hint, out Label? hintLabel, bool fill = true) =>
            cards
                ? SettingsUi.Field(label, ctl, hint, out hintLabel, fill: fill)
                : Dlg.Field(label, ctl, hint, out hintLabel);

        _initialBook = book.Clone();
        _initialBook.Normalize();
        _accounts = _initialBook.Accounts.Select(a => a.Clone()).ToList();
        _activeEmail = _initialBook.Active?.Email ?? "";
        _currentStorage = storage.Clone().Normalized();
        _initialStorage = _currentStorage.Clone();

        _list = new ListBox
        {
            BackColor = t.BgInput,
            ForeColor = t.Fg,
            BorderStyle = BorderStyle.FixedSingle,
            IntegralHeight = false,
            Height = 118,
            Margin = new Padding(0, 2, 0, 4),
        };
        _list.SelectedIndexChanged += (_, _) => UpdateButtons();
        _list.DoubleClick += (_, _) => EditSelected();

        var add = Dlg.SmallButton("Add...");
        _edit = Dlg.SmallButton("Edit...");
        _remove = Dlg.SmallButton("Remove");
        _use = Dlg.SmallButton("Set as current");
        add.Margin = new Padding(0, 2, 6, 2);
        _use.Margin = new Padding(0, 2, 0, 2);
        add.Click += (_, _) => AddAccount();
        _edit.Click += (_, _) => EditSelected();
        _remove.Click += (_, _) => RemoveSelected();
        _use.Click += (_, _) => UseSelected();
        var buttons = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            WrapContents = false,
            Margin = new Padding(0, 0, 0, 2),
        };
        buttons.Controls.Add(add);
        buttons.Controls.Add(_edit);
        buttons.Controls.Add(_remove);
        buttons.Controls.Add(_use);

        _emptyHint = Dlg.Label("No accounts yet. Use Add... to set up a mailbox.", muted: true);
        _emptyHint.Margin = new Padding(0, 2, 0, 0);
        if (cards) _emptyHint.MaximumSize = new Size(resolvedHintWidth, 0);

        AddRow(Group("Accounts", _list, buttons, _emptyHint));

        _syncMinutes = Dlg.Input(_currentStorage.SyncMinutes.ToString(CultureInfo.InvariantCulture), 120);
        _recentLimit = Dlg.Input(_currentStorage.RecentCount.ToString(CultureInfo.InvariantCulture), 120);
        AddRow(Group("Mailbox sync",
            MakeField("Check for new mail every (minutes)", _syncMinutes,
                "New mail is downloaded in the background at this interval. The mailbox window shows only messages saved on this computer.", out var syncHint, false),
            MakeField("Messages to download initially", _recentLimit,
                "The first sync of each folder downloads this many of its newest messages. Later syncs only download new mail.", out var recentHint, false)));
        syncHint!.MaximumSize = new Size(resolvedHintWidth, 0);
        recentHint!.MaximumSize = new Size(resolvedHintWidth, 0);

        _storageFolder = Dlg.Input(_currentStorage.Folder);
        _storageLimit = Dlg.Input(_currentStorage.LimitMb.ToString(CultureInfo.InvariantCulture), 120);
        var browse = Dlg.SmallButton("Browse...");
        browse.Margin = new Padding(6, 3, 0, 3);
        browse.Click += (_, _) => PickStorageFolder();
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
        _storageFolder.Dock = DockStyle.Fill;
        folderRow.Controls.Add(_storageFolder, 0, 0);
        folderRow.Controls.Add(browse, 1, 0);

        _keepLocalFolder = Dlg.Check("Always keep the local folder path", _currentStorage.KeepLocalFolder);
        var keepHint = Dlg.Label("When checked, downloading the cloud configuration keeps this PC's folder path.", muted: true);
        keepHint.MaximumSize = new Size(cards ? Math.Max(120, resolvedHintWidth - 20) : hintWidth + 168, 0);
        keepHint.Margin = new Padding(20, 0, 0, 4);

        AddRow(Group("Local storage",
            MakeField("Storage folder", folderRow,
                Loc.F("Leave empty for the default folder ({0}).", AppStore.Dir), out var folderHint),
            _keepLocalFolder,
            keepHint,
            MakeField("Size limit (MB)", _storageLimit,
                "0 means no limit. When the folder exceeds this size, the oldest local message copies are deleted from this computer, not from the mail server, and are not downloaded again.", out var limitHint, false)));
        folderHint!.MaximumSize = new Size(resolvedHintWidth, 0);
        limitHint!.MaximumSize = new Size(resolvedHintWidth, 0);

        _message = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(cards ? SettingsUi.CardInnerWidth : hintWidth + 168, 0),
            Margin = new Padding(0, 8, 0, 0),
            Visible = false,
        };
        AddRow(_message);
        RefreshList();
    }

    private void AddRow(Control c)
    {
        c.Dock = DockStyle.Top;
        RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(c, 0, RowCount);
        RowCount++;
    }

    /// <summary>Validates and returns the edited accounts and storage, or null with an error message.</summary>
    public MailAccountsDialogResult? TryRead(out string error)
    {
        error = "";
        var storage = ReadStorage(out error);
        if (storage == null) return null;
        var book = new MailAccountBook
        {
            Accounts = _accounts.Select(a => a.Clone()).ToList(),
            ActiveEmail = _activeEmail,
        };
        book.Normalize();
        return new MailAccountsDialogResult(book, storage);
    }

    /// <summary>True when the result differs from the accounts and storage the panel opened with.</summary>
    public bool HasChanges(MailAccountsDialogResult result)
    {
        if (!_initialStorage.SameAs(result.Storage)) return true;
        if (!string.Equals(_initialBook.ActiveEmail, result.Book.ActiveEmail, StringComparison.OrdinalIgnoreCase)) return true;
        if (_initialBook.Accounts.Count != result.Book.Accounts.Count) return true;
        for (var i = 0; i < _initialBook.Accounts.Count; i++)
            if (!SameAccount(_initialBook.Accounts[i], result.Book.Accounts[i])) return true;
        return false;
    }

    private static bool SameAccount(MailAccount a, MailAccount b) =>
        string.Equals(a.Email, b.Email, StringComparison.OrdinalIgnoreCase) &&
        a.Name == b.Name && a.Username == b.Username && a.Password == b.Password &&
        string.Equals(a.ImapHost, b.ImapHost, StringComparison.OrdinalIgnoreCase) &&
        a.ImapPort == b.ImapPort && a.ImapSecurity == b.ImapSecurity &&
        string.Equals(a.SmtpHost, b.SmtpHost, StringComparison.OrdinalIgnoreCase) &&
        a.SmtpPort == b.SmtpPort && a.SmtpSecurity == b.SmtpSecurity &&
        a.Icon == b.Icon;

    public void ShowError(string text)
    {
        _message.Text = text;
        _message.ForeColor = ThemeManager.Active.Danger;
        _message.Visible = true;
    }

    public void ClearError()
    {
        _message.Text = "";
        _message.Visible = false;
    }

    private bool IsActive(MailAccount account) =>
        string.Equals(account.Email, _activeEmail, StringComparison.OrdinalIgnoreCase);

    private string LabelFor(MailAccount a)
    {
        var label = string.Equals(a.DisplayName, a.Email, StringComparison.OrdinalIgnoreCase)
            ? a.Email
            : $"{a.DisplayName} <{a.Email}>";
        return IsActive(a) ? label + "  (" + Loc.T("current") + ")" : label;
    }

    private void RefreshList(string? selectEmail = null)
    {
        var selected = selectEmail;
        if (selected == null && _list.SelectedIndex >= 0 && _list.SelectedIndex < _accounts.Count)
            selected = _accounts[_list.SelectedIndex].Email;
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var a in _accounts) _list.Items.Add(LabelFor(a));
        _list.EndUpdate();
        var index = -1;
        if (selected != null)
            for (var i = 0; i < _accounts.Count; i++)
                if (string.Equals(_accounts[i].Email, selected, StringComparison.OrdinalIgnoreCase))
                {
                    index = i;
                    break;
                }
        if (index < 0 && _accounts.Count > 0) index = 0;
        _list.SelectedIndex = index;
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        var idx = _list.SelectedIndex;
        var has = idx >= 0 && idx < _accounts.Count;
        _edit.Enabled = has;
        _remove.Enabled = has;
        _use.Enabled = has && !IsActive(_accounts[idx]);
        _emptyHint.Visible = _accounts.Count == 0;
    }

    private void AddAccount()
    {
        var saved = MailAccountDialog.Show(FindForm(), null, _accounts.Select(a => a.Email));
        if (saved == null) return;
        _accounts.Add(saved);
        _activeEmail = saved.Email;
        RefreshList(saved.Email);
    }

    private void EditSelected()
    {
        var idx = _list.SelectedIndex;
        if (idx < 0 || idx >= _accounts.Count) return;
        var original = _accounts[idx];
        var wasActive = IsActive(original);
        var saved = MailAccountDialog.Show(FindForm(), original.Clone(),
            _accounts.Where((_, i) => i != idx).Select(a => a.Email));
        if (saved == null) return;
        _accounts[idx] = saved;
        if (wasActive) _activeEmail = saved.Email;
        RefreshList(saved.Email);
    }

    private void RemoveSelected()
    {
        var idx = _list.SelectedIndex;
        if (idx < 0 || idx >= _accounts.Count) return;
        var wasActive = IsActive(_accounts[idx]);
        _accounts.RemoveAt(idx);
        if (wasActive) _activeEmail = _accounts.Count > 0 ? _accounts[0].Email : "";
        var next = _accounts.Count > 0 ? _accounts[Math.Min(idx, _accounts.Count - 1)].Email : null;
        RefreshList(next);
    }

    private void UseSelected()
    {
        var idx = _list.SelectedIndex;
        if (idx < 0 || idx >= _accounts.Count) return;
        _activeEmail = _accounts[idx].Email;
        RefreshList(_activeEmail);
    }

    private void PickStorageFolder()
    {
        var initial = _storageFolder.Text.Trim();
        if (initial.Length > 0)
        {
            try { initial = MailStorageLayout.NormalizeFolder(initial); }
            catch (Exception ex)
            {
                AppLog.Warn($"Mail: storage folder path '{initial}' is not valid; using the app data folder.", ex);
                initial = "";
            }
        }
        if (initial.Length == 0 || !Directory.Exists(initial)) initial = AppStore.Dir;
        using var folder = new FolderBrowserDialog
        {
            Description = Loc.T("Choose the folder for local mail storage"),
            UseDescriptionForTitle = true,
            SelectedPath = initial,
        };
        if (folder.ShowDialog(FindForm()) == DialogResult.OK && !string.IsNullOrWhiteSpace(folder.SelectedPath))
            _storageFolder.Text = folder.SelectedPath;
    }

    private MailStorageSettings? ReadStorage(out string error)
    {
        error = "";
        var folder = _storageFolder.Text.Trim();
        if (folder.Length > 0 && !MailFolderPreparation.TryPrepare(folder, out folder, out var folderError))
        {
            error = Loc.F("The storage folder cannot be used. {0}", folderError);
            return null;
        }
        if (!int.TryParse(_storageLimit.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var limit) || limit < 0)
        {
            error = Loc.T("The size limit must be 0 (no limit) or a whole number of megabytes.");
            return null;
        }
        if (!int.TryParse(_recentLimit.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var recent) ||
            recent < MailStorageSettings.MinRecentCount || recent > MailStorageSettings.MaxRecentCount)
        {
            error = Loc.F("Enter a number from {0} to {1}.",
                MailStorageSettings.MinRecentCount, MailStorageSettings.MaxRecentCount);
            return null;
        }
        if (!int.TryParse(_syncMinutes.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var syncMinutes) ||
            syncMinutes < MailStorageSettings.MinSyncMinutes || syncMinutes > MailStorageSettings.MaxSyncMinutes)
        {
            error = Loc.F("Enter a whole number of minutes from {0} to {1}.",
                MailStorageSettings.MinSyncMinutes, MailStorageSettings.MaxSyncMinutes);
            return null;
        }
        var storage = new MailStorageSettings
        {
            Folder = folder,
            LimitMb = limit,
            RecentCount = recent,
            SyncMinutes = syncMinutes,
            KeepLocalFolder = _keepLocalFolder.Checked,
        };
        if (!MailStorageMigration.Validate(MailStorageLayout.For(_currentStorage), MailStorageLayout.For(storage), out var storageError))
        {
            error = storageError ?? Loc.T("The mail storage folder cannot be inside the folder already in use.");
            return null;
        }
        return storage;
    }
}
