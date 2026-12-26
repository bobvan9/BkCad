// IT administrator dialog: rename a remote host, add a note shown to users
// and turn remote control on or off for Windows hosts.

using BkCad.App.Chrome;
using BkCad.Editor;

namespace BkCad.App.Remote;

internal sealed class RemoteHostEditDialog : ShellDialog
{
    private const int MaxNameLength = 100;
    private const int MaxNoteLength = 300;

    private readonly RemoteHostRowDto _row;
    private readonly ErpRemoteClient _client;
    private readonly TextBox _name;
    private readonly TextBox _note;
    private readonly CheckBox _enabled;
    private readonly Label _message;
    private readonly Button _saveButton;
    private bool _busy;

    internal RemoteHostRowDto? SavedRow { get; private set; }

    private RemoteHostEditDialog(RemoteHostRowDto row, ErpRemoteClient client) : base("Edit remote host", 440)
    {
        _row = row;
        _client = client;
        _name = Dlg.Input(row.Name);
        _name.MaxLength = MaxNameLength;
        _note = Dlg.Input(row.Note);
        _note.MaxLength = MaxNoteLength;
        _enabled = Dlg.Check("Allow remote control", row.RemoteEnabled);
        _enabled.Enabled = row.IsWindows;

        Add(Dlg.Field("Name", _name));
        Add(Dlg.Field("Note", _note, "Shown under the host name to every ERP user who can see this host."));
        if (row.IsWindows)
            Add(Dlg.Section("Remote control", _enabled));
        else
            Add(Dlg.Section("Remote control", _enabled,
                Dlg.Label("Only Windows hosts can be controlled.", muted: true)));

        _message = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(410, 0),
            Margin = new Padding(0, 8, 0, 0),
            Visible = false,
        };
        Add(_message);

        Action("Cancel", primary: false);
        _saveButton = Footer("Save", OnSave, primary: true);
    }

    internal static RemoteHostRowDto? Show(IWin32Window? owner, RemoteHostRowDto row, ErpRemoteClient client)
    {
        using var dlg = new RemoteHostEditDialog(row, client);
        dlg.ShowDialog(owner);
        return dlg.SavedRow;
    }

    private void ShowMessage(string text)
    {
        _message.Text = text;
        _message.ForeColor = T.Danger;
        _message.Visible = text.Length > 0;
    }

    private async void OnSave()
    {
        if (_busy) return;
        string name = _name.Text.Trim();
        if (name.Length == 0)
        {
            ShowMessage(Loc.T("Enter a name for this host."));
            return;
        }
        if (name.Length > MaxNameLength)
        {
            ShowMessage(Loc.F("The name can be at most {0} characters.", MaxNameLength));
            return;
        }
        string note = _note.Text.Trim();
        if (note.Length > MaxNoteLength)
        {
            ShowMessage(Loc.F("The note can be at most {0} characters.", MaxNoteLength));
            return;
        }
        bool? remoteEnabled = _row.IsWindows ? _enabled.Checked : null;
        _busy = true;
        _saveButton.Enabled = false;
        ShowMessage("");
        try
        {
            SavedRow = await _client.UpdateHostAsync(_row.Id, remoteEnabled, name, note).ConfigureAwait(true);
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (RemoteApiException ex)
        {
            ShowMessage(ex.Message);
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or OperationCanceledException or IOException)
        {
            ShowMessage(Loc.T("Could not reach the ERP server. Check the network and try again."));
        }
        finally
        {
            _busy = false;
            if (!IsDisposed) _saveButton.Enabled = true;
        }
    }
}
