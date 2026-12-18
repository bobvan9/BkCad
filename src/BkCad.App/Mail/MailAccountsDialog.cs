// The mailbox account manager: the list of configured accounts, adding,
// editing, removing and choosing the current one, plus the local storage
// folder and size limit shared by all accounts. Account edits are verified by
// MailAccountDialog before they join the list; the workspace persists the
// result and applies it.

using System.Globalization;
using BkCad.App.Chrome;
using BkCad.Editor;

namespace BkCad.App.Mail;

internal sealed record MailAccountsDialogResult(MailAccountBook Book, MailStorageSettings Storage);

internal sealed class MailAccountsDialog : ShellDialog
{
    private readonly ListBox _list;
    private readonly Button _edit, _remove, _use;
    private readonly Label _emptyHint;
    private readonly TextBox _storageFolder, _storageLimit;
    private readonly Label _message;
    private readonly List<MailAccount> _accounts;
    private readonly MailStorageSettings _currentStorage;
    private string _activeEmail;

    /// <summary>The accounts and storage chosen on OK, or null when the dialog was cancelled.</summary>
    internal MailAccountsDialogResult? Saved { get; private set; }

    private MailAccountsDialog(MailAccountBook book, MailStorageSettings storage)
        : base("Mail accounts", 580)
    {
        _accounts = book.Accounts.Select(a => a.Clone()).ToList();
        _activeEmail = book.Active?.Email ?? "";
        _currentStorage = storage.Clone().Normalized();

        _list = new ListBox
        {
            BackColor = T.BgInput,
            ForeColor = T.Fg,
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

        Add(Dlg.Section("Accounts", _list, buttons, _emptyHint));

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

        Add(Dlg.Section("Local storage",
            Dlg.Field("Storage folder", folderRow,
                Loc.F("Leave empty for the default folder ({0}).", AppStore.Dir)),
            Dlg.Field("Size limit (MB)", _storageLimit,
                "0 means no limit. When the folder is full, the oldest local message copies are deleted; messages on the mail server stay.")));

        _message = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(540, 0),
            Margin = new Padding(0, 8, 0, 0),
            Visible = false,
        };
        Add(_message);

        Action("Cancel", primary: false);
        Action("OK", primary: true, OnSave);
        RefreshList();
    }

    internal static MailAccountsDialogResult? Show(IWin32Window? owner, MailAccountBook book, MailStorageSettings storage)
    {
        using var dlg = new MailAccountsDialog(book, storage);
        dlg.ShowDialog(owner);
        return dlg.Saved;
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
        var saved = MailAccountDialog.Show(this, null, _accounts.Select(a => a.Email));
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
        var saved = MailAccountDialog.Show(this, original.Clone(),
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
            catch (Exception) { initial = ""; }
        }
        if (initial.Length == 0 || !Directory.Exists(initial)) initial = AppStore.Dir;
        using var folder = new FolderBrowserDialog
        {
            Description = Loc.T("Choose the folder for local mail storage"),
            UseDescriptionForTitle = true,
            SelectedPath = initial,
        };
        if (folder.ShowDialog(this) == DialogResult.OK && !string.IsNullOrWhiteSpace(folder.SelectedPath))
            _storageFolder.Text = folder.SelectedPath;
    }

    private MailStorageSettings? ReadStorage(out string error)
    {
        error = "";
        var folder = _storageFolder.Text.Trim();
        if (folder.Length > 0)
        {
            try
            {
                folder = MailStorageLayout.NormalizeFolder(folder);
                Directory.CreateDirectory(folder);
                var probe = Path.Combine(folder, ".bkcad-write-test-" + Guid.NewGuid().ToString("N"));
                using (File.Create(probe, 1, FileOptions.DeleteOnClose)) { }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                or NotSupportedException or System.Security.SecurityException)
            {
                error = Loc.F("The storage folder cannot be used. {0}", ex.Message);
                return null;
            }
        }
        if (!int.TryParse(_storageLimit.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var limit) || limit < 0)
        {
            error = Loc.T("The size limit must be 0 (no limit) or a whole number of megabytes.");
            return null;
        }
        var storage = new MailStorageSettings { Folder = folder, LimitMb = limit };
        if (!MailStorageMigration.Validate(MailStorageLayout.For(_currentStorage), MailStorageLayout.For(storage), out var storageError))
        {
            error = storageError ?? Loc.T("The mail storage folder cannot be inside the folder already in use.");
            return null;
        }
        return storage;
    }

    private void ShowMessage(string text)
    {
        _message.Text = text;
        _message.ForeColor = T.Danger;
        _message.Visible = true;
    }

    private bool OnSave()
    {
        var storage = ReadStorage(out var error);
        if (storage == null)
        {
            ShowMessage(error);
            return false;
        }
        var book = new MailAccountBook
        {
            Accounts = _accounts.Select(a => a.Clone()).ToList(),
            ActiveEmail = _activeEmail,
        };
        book.Normalize();
        Saved = new MailAccountsDialogResult(book, storage);
        return true;
    }
}
