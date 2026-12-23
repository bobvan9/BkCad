// REMOTE workspace: lists the signed-in ERP user's own hosts and other users'
// hosts, registers this PC as a host and launches standalone BkRemote (RustDesk)
// session windows, one per connection, so several PCs can be connected at once.

using System.Net.Http;
using BkCad.App.Chrome;
using BkCad.App.Roam;
using BkCad.Editor;
using BkCad.Remote;
using Timer = System.Windows.Forms.Timer;

namespace BkCad.App.Remote;

internal sealed class RemoteWorkspace : Panel
{
    private readonly RibbonBar _ribbon;
    private readonly RemoteHostListControl _list;
    private readonly Label _notice;
    private readonly Timer _noticeTimer;
    private readonly Timer _refreshTimer;
    private readonly RemoteSessionHost _launcher = new();
    private readonly RemoteNasOpener _nasOpener = new();
    private ThemeMode _theme = ThemeMode.System;

    private List<RemoteHostRowDto> _hosts = new();
    private List<RemoteNasFolderDto> _nasFolders = new();
    private List<RemoteNasAddressDto> _nasAddresses = new();
    private readonly HashSet<int> _visibilityBusy = new();
    private bool _isAdmin;
    private string _server = "";
    private string _serverKey = "";
    private string _localRustDeskId = "";
    private bool _loading;
    private bool _nasLoading = true;
    private string _error = "";
    private string _nasError = "";
    private bool _busy;
    private bool _hostActionBusy;
    private bool _refreshing;
    private bool _refreshAgain;
    private bool _openingNas;
    private bool _nasCredentialUnsupported;
    private int _sessionEpoch;

    public RemoteWorkspace()
    {
        BackColor = ModuleTheme.Ui(ModuleKind.Remote).BgApp;
        AccessibleName = Loc.T("Remote assistance");

        _ribbon = new RibbonBar
        {
            AccessibleName = Loc.T("Remote assistance"),
            Visible = true,
            Theme = static () => ModuleTheme.Ui(ModuleKind.Remote),
        };
        _ribbon.SetTabs(RemoteRibbon.Build(this));
        _ribbon.HeightChanged += LayoutChrome;

        _list = new RemoteHostListControl();
        _list.RefreshRequested += Reload;
        _list.ConnectRequested += row => _ = ConnectAsync(row);
        _list.EditRequested += EditHost;
        _list.VisibilityRequested += row => _ = ToggleHostHiddenAsync(row);
        _list.NasFolderRequested += OpenNasFolder;

        _notice = new Label
        {
            AutoSize = true,
            Visible = false,
            Padding = new Padding(14, 7, 14, 8),
            Font = ChromeStyle.Ui(12.5f),
            TextAlign = ContentAlignment.MiddleCenter,
        };

        _noticeTimer = new Timer { Interval = 2600 };
        _noticeTimer.Tick += (_, _) =>
        {
            _noticeTimer.Stop();
            _notice.Visible = false;
        };

        _refreshTimer = new Timer { Interval = 30000 };
        _refreshTimer.Tick += (_, _) =>
        {
            if (Visible && !_hostActionBusy && ErpSessionUi.Connected) Reload();
        };

        Controls.Add(_ribbon);
        Controls.Add(_list);
        Controls.Add(_notice);
        Resize += (_, _) => LayoutChrome();
        VisibleChanged += (_, _) =>
        {
            if (Visible)
            {
                LayoutChrome();
                if (ErpSessionUi.Connected) _refreshTimer.Start();
            }
            else
            {
                _refreshTimer.Stop();
            }
        };
        _list.SetSignedOut(!ErpSessionUi.Connected);
        ApplyTheme(_theme);
        LayoutChrome();
    }

    public bool Busy => _hostActionBusy;

    /// <summary>Raised when host data changed, so the title bar can repaint.</summary>
    public event Action? StateChanged;

    /// <summary>Shows the workspace, reloads the host list and starts the periodic refresh.</summary>
    public void Activate()
    {
        LayoutChrome();
        if (ErpSessionUi.Connected)
        {
            _refreshTimer.Start();
            Reload();
        }
        else
        {
            ShowSignedOut();
        }
        _list.Focus();
    }

    /// <summary>Called when the linked ERP session starts or ends.</summary>
    public void OnErpSessionChanged()
    {
        if (IsDisposed) return;
        _sessionEpoch++;
        if (!ErpSessionUi.Connected)
        {
            ShowSignedOut();
            return;
        }
        _hosts.Clear();
        _nasFolders.Clear();
        _nasAddresses.Clear();
        _error = "";
        _nasError = "";
        _nasCredentialUnsupported = false;
        _list.SetSignedOut(false);
        _list.SetHosts(_hosts, false, _localRustDeskId);
        _list.SetState(false, "");
        _ribbon.RefreshState();
        _ribbon.Invalidate();
        _list.Invalidate();
        if (Visible)
        {
            _refreshTimer.Start();
            Reload();
        }
        StateChanged?.Invoke();
    }

    private void ShowSignedOut()
    {
        _refreshTimer.Stop();
        _hosts.Clear();
        _nasFolders.Clear();
        _nasAddresses.Clear();
        _isAdmin = false;
        _server = "";
        _serverKey = "";
        _error = "";
        _nasError = "";
        _loading = false;
        _nasLoading = false;
        _list.SetHosts(_hosts, false, _localRustDeskId);
        _list.SetNas(_nasFolders, false, "");
        _list.SetSignedOut(true);
        _ribbon.RefreshState();
        _ribbon.Invalidate();
        _list.Invalidate();
        StateChanged?.Invoke();
    }

    public async void Reload()
    {
        if (!ErpSessionUi.Connected)
        {
            ShowSignedOut();
            return;
        }
        if (_refreshing)
        {
            _refreshAgain = true;
            return;
        }
        _refreshing = true;
        try
        {
            do
            {
                _refreshAgain = false;
                await RefreshOnceAsync().ConfigureAwait(true);
            } while (_refreshAgain && !IsDisposed && Visible && ErpSessionUi.Connected);
        }
        finally
        {
            _refreshing = false;
            if (!IsDisposed) _ribbon.RefreshState();
        }
    }

    private async Task RefreshOnceAsync()
    {
        if (!ErpSessionUi.Connected)
        {
            ShowSignedOut();
            return;
        }
        var epoch = _sessionEpoch;
        if (_hosts.Count == 0) _loading = true;
        _error = "";
        _list.SetSignedOut(false);
        _list.SetState(_loading, "");
        Task nasTask = RefreshNasAsync(epoch);
        try
        {
            try
            {
                var reply = await ErpRemoteClient.Shared.GetHostsAsync().ConfigureAwait(true);
                if (IsDisposed || epoch != _sessionEpoch) return;
                if (!ErpSessionUi.Connected)
                {
                    ShowSignedOut();
                    return;
                }
                string localId = await RemoteHostProvisioner.Shared.ResolveLocalRustDeskIdAsync().ConfigureAwait(true);
                if (IsDisposed || epoch != _sessionEpoch) return;
                if (localId.Length > 0) _localRustDeskId = localId;
                _hosts = reply.Hosts.ToList();
                _isAdmin = reply.IsAdmin;
                _server = RemoteSecrets.IsValidServer(reply.Server) ? reply.Server.Trim() : "";
                _serverKey = RemoteSecrets.IsValidKey(reply.ServerKey) ? reply.ServerKey.Trim() : "";
                _loading = false;
                _error = "";
                _list.SetHosts(_hosts, _isAdmin, _localRustDeskId);
                _list.SetState(false, "");
                StateChanged?.Invoke();
            }
            catch (RemoteApiException ex)
            {
                if (IsDisposed || epoch != _sessionEpoch) return;
                _loading = false;
                _error = ex.Message;
                AppLog.Warn("Remote: could not load the host list: " + ex.Message);
                _list.SetState(false, _error);
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
            {
                if (IsDisposed || epoch != _sessionEpoch) return;
                _loading = false;
                _error = Loc.T("Could not reach the ERP server. Check the network and try again.");
                AppLog.Warn("Remote: could not load the host list.", ex);
                _list.SetState(false, _error);
            }
        }
        finally
        {
            await nasTask.ConfigureAwait(true);
        }
    }

    private async Task RefreshNasAsync(int epoch)
    {
        if (!ErpSessionUi.Connected) return;
        if (_nasFolders.Count == 0) _nasLoading = true;
        _list.SetNas(_nasFolders, _nasLoading, _nasError);
        try
        {
            var reply = await ErpRemoteClient.Shared.GetNasAsync().ConfigureAwait(true);
            if (IsDisposed || epoch != _sessionEpoch) return;
            if (!ErpSessionUi.Connected) return;
            _nasFolders = reply.Folders.ToList();
            _nasAddresses = reply.Addresses.ToList();
            _nasError = "";
        }
        catch (RemoteApiException ex)
        {
            if (IsDisposed || epoch != _sessionEpoch) return;
            _nasError = ex.Message;
            AppLog.Warn("Remote: could not load NAS folders: " + ex.Message);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
        {
            if (IsDisposed || epoch != _sessionEpoch) return;
            _nasError = Loc.T("Could not reach the ERP server. Check the network and try again.");
            AppLog.Warn("Remote: could not load NAS folders.", ex);
        }
        finally
        {
            _nasLoading = false;
            if (!IsDisposed && epoch == _sessionEpoch && !_list.IsDisposed) _list.SetNas(_nasFolders, _nasLoading, _nasError);
        }
    }

    private void OpenNasFolder(RemoteNasFolderDto folder)
    {
        if (IsDisposed || _openingNas) return;
        _ = OpenNasFolderAsync(folder);
    }

    private async Task OpenNasFolderAsync(RemoteNasFolderDto folder)
    {
        _openingNas = true;
        try
        {
            string host = RemoteNasRouting.SelectHost(_nasAddresses, RemoteNasNetwork.LocalIPv4Addresses());
            if (host.Length == 0)
            {
                ShowNotice(Loc.T("No usable NAS access address is configured. Contact the administrator."));
                return;
            }
            string? unc = RemoteNasRouting.BuildUncPath(host, folder.Path);
            if (unc == null)
            {
                ShowNotice(Loc.T("This NAS folder shortcut is invalid."));
                return;
            }

            var (existingOpened, needsCredential, existingError) = await Task.Run(() =>
            {
                bool ok = _nasOpener.TryOpenExisting(unc, out bool need, out string message);
                return (ok, need, message);
            }).ConfigureAwait(true);
            if (IsDisposed) return;
            if (existingOpened) return;
            if (!needsCredential)
            {
                ShowNotice(Loc.F("Could not open the NAS folder: {0}", existingError));
                return;
            }

            RemoteNasCredentialDto? credential = null;
            if (!_nasCredentialUnsupported)
            {
                try
                {
                    credential = await ErpRemoteClient.Shared.GetNasCredentialAsync().ConfigureAwait(true);
                }
                catch (RemoteApiException ex) when (ex.Code is "http_404" or "erp_404")
                {
                    _nasCredentialUnsupported = true;
                    AppLog.Warn("Remote: the ERP server does not offer NAS credentials; using existing Windows credentials.");
                }
                catch (RemoteApiException ex)
                {
                    if (!IsDisposed) ShowNotice(ex.Message);
                    return;
                }
                catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
                {
                    if (!IsDisposed) ShowNotice(Loc.T("Could not reach the ERP server. Check the network and try again."));
                    AppLog.Warn("Remote: could not load NAS credentials.", ex);
                    return;
                }
            }
            if (IsDisposed) return;
            var (opened, error) = await Task.Run(() =>
            {
                bool ok = _nasOpener.TryOpen(unc, credential, out string message);
                return (ok, message);
            }).ConfigureAwait(true);
            if (!IsDisposed && !opened)
                ShowNotice(Loc.F("Could not open the NAS folder: {0}", error));
        }
        finally
        {
            _openingNas = false;
        }
    }

    private async Task ToggleHostHiddenAsync(RemoteHostRowDto row)
    {
        if (!row.IsOwn || IsDisposed || !_visibilityBusy.Add(row.Id)) return;
        try
        {
            var updated = await ErpRemoteClient.Shared.UpdateHostVisibilityAsync(row.Id, !row.Hidden)
                .ConfigureAwait(true);
            if (IsDisposed) return;
            int index = _hosts.FindIndex(h => h.Id == updated.Id);
            if (index >= 0) _hosts[index] = updated;
            _list.SetHosts(_hosts, _isAdmin, _localRustDeskId);
            ShowNotice(updated.Hidden
                ? Loc.T("This host is now hidden from other ERP users.")
                : Loc.T("This host is now visible to other ERP users."));
            StateChanged?.Invoke();
        }
        catch (RemoteApiException ex)
        {
            if (!IsDisposed) ShowNotice(ex.Message);
            AppLog.Warn("Remote: could not update the host visibility: " + ex.Message);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
        {
            if (!IsDisposed) ShowNotice(Loc.T("Could not reach the ERP server. Check the network and try again."));
            AppLog.Warn("Remote: could not reach the ERP server to update the host visibility.", ex);
        }
        finally
        {
            _visibilityBusy.Remove(row.Id);
        }
    }

    public async void RegisterThisPc()
    {
        await RunHostActionAsync(
            () => RemoteHostProvisioner.Shared.TryProvisionAsync(manual: true),
            Loc.T("Registering this PC..."),
            Loc.T("Register this PC"),
            RegistrationResultMessage,
            ex => Loc.F("Could not register this PC as a remote host: {0}", ex.Message),
            "Remote: manual host registration failed.").ConfigureAwait(true);
    }

    public async void RebindThisPc()
    {
        await RunHostActionAsync(
            () => RemoteHostProvisioner.Shared.TryRebindAsync(manual: true),
            Loc.T("Rebinding this PC..."),
            Loc.T("Rebind this PC"),
            RebindResultMessage,
            ex => Loc.F("Could not rebind this PC as a remote host: {0}", ex.Message),
            "Remote: manual host rebind failed.").ConfigureAwait(true);
    }

    public async void RepairRemoteConfig()
    {
        await RunHostActionAsync(
            () => RemoteHostProvisioner.Shared.TryRepairAsync(manual: true),
            Loc.T("Repairing remote configuration..."),
            Loc.T("Repair remote config"),
            RepairResultMessage,
            ex => Loc.F("Could not repair the remote configuration: {0}", ex.Message),
            "Remote: manual remote configuration repair failed.").ConfigureAwait(true);
    }

    private async Task RunHostActionAsync(
        Func<Task<RemoteProvisionResult?>> action,
        string progressMessage,
        string title,
        Func<RemoteProvisionResult?, string> buildMessage,
        Func<Exception, string> buildExceptionMessage,
        string logMessage)
    {
        if (_hostActionBusy || !ErpSessionUi.Connected)
        {
            _ribbon.RefreshState();
            return;
        }
        _hostActionBusy = true;
        _ribbon.RefreshState();
        ShowNotice(progressMessage);
        try
        {
            var result = await action().ConfigureAwait(true);
            if (IsDisposed) return;
            ShowNotice("");
            if (result?.Status == RemoteProvisionStatus.Registered && result.RustDeskId.Length > 0)
                _localRustDeskId = result.RustDeskId;
            bool ok = result?.Status == RemoteProvisionStatus.Registered;
            MessageBox.Show(FindForm(), buildMessage(result), title,
                MessageBoxButtons.OK, ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
            if (IsDisposed) return;
            if (ok && ErpSessionUi.Connected) await RefreshOnceAsync().ConfigureAwait(true);
            StateChanged?.Invoke();
        }
        catch (Exception ex)
        {
            AppLog.Warn(logMessage, ex);
            if (!IsDisposed)
            {
                ShowNotice("");
                MessageBox.Show(FindForm(), buildExceptionMessage(ex), title,
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        finally
        {
            _hostActionBusy = false;
            if (!IsDisposed) _ribbon.RefreshState();
        }
    }

    internal static string RegistrationResultMessage(RemoteProvisionResult? result)
    {
        string message = (result?.Message ?? "").Trim();
        if (message.Length > 0) return message;
        return result?.Status == RemoteProvisionStatus.Registered
            ? Loc.T("This PC is registered as a remote host.")
            : Loc.T("Could not register this PC as a remote host.");
    }

    internal static string RebindResultMessage(RemoteProvisionResult? result)
    {
        string message = (result?.Message ?? "").Trim();
        if (message.Length > 0) return message;
        return result?.Status == RemoteProvisionStatus.Registered
            ? Loc.T("This PC is rebound as a remote host.")
            : Loc.T("Could not rebind this PC as a remote host.");
    }

    internal static string RepairResultMessage(RemoteProvisionResult? result)
    {
        string message = (result?.Message ?? "").Trim();
        if (message.Length > 0) return message;
        return result?.Status == RemoteProvisionStatus.Registered
            ? Loc.T("Remote configuration is repaired.")
            : Loc.T("Could not repair the remote configuration.");
    }

    /// <summary>Shows a short transient notice on top of the workspace.</summary>
    public void ShowNotice(string message)
    {
        if (IsDisposed) return;
        if (string.IsNullOrEmpty(message))
        {
            _noticeTimer.Stop();
            _notice.Visible = false;
            return;
        }
        var t = ModuleTheme.Ui(ModuleKind.Remote);
        _notice.BackColor = t.TooltipBg;
        _notice.ForeColor = t.TooltipFg;
        _notice.Text = message;
        _notice.Visible = true;
        _notice.BringToFront();
        LayoutNotice();
        _noticeTimer.Stop();
        _noticeTimer.Start();
    }

    private void LayoutNotice()
    {
        if (!_notice.Visible) return;
        var s = ChromeStyle.Scale(this);
        int top = (int)MathF.Ceiling(_ribbon.HeightCss * s) + 10;
        int left = Math.Max(8, (ClientSize.Width - _notice.Width) / 2);
        _notice.SetBounds(left, top, _notice.Width, _notice.Height);
    }

    private async Task ConnectAsync(RemoteHostRowDto row)
    {
        if (_busy) return;
        if (!row.CanControl)
        {
            ShowNotice(row.IsWindows
                ? Loc.T("Remote control is turned off for this host.")
                : Loc.T("This host cannot be controlled."));
            return;
        }
        if (!row.Online)
        {
            ShowNotice(Loc.T("This host is offline."));
            return;
        }
        _busy = true;
        bool ownPassword = row.IsOwn && RemoteSecrets.IsValidPassword(row.Password);
        var request = new RemoteConnectRequest(
            row.RustDeskId,
            ownPassword ? row.Password : null,
            RequestApproval: !ownPassword,
            _server,
            _serverKey);
        ShowNotice(Loc.T("Opening remote session..."));
        try
        {
            var result = await _launcher.ConnectAsync(request).ConfigureAwait(true);
            if (IsDisposed) return;
            ShowNotice(result.Ok ? "" : result.Error);
        }
        finally
        {
            _busy = false;
        }
    }

    private void EditHost(RemoteHostRowDto row)
    {
        var updated = RemoteHostEditDialog.Show(FindForm(), row, ErpRemoteClient.Shared);
        if (updated != null) Reload();
    }

    /// <summary>Keyboard shortcuts handled by the host window while this workspace is active.</summary>
    public bool HandleKey(Keys keyData)
    {
        if (keyData == Keys.F5)
        {
            Reload();
            return true;
        }
        if (keyData == Keys.Escape && _notice.Visible)
        {
            _notice.Visible = false;
            _noticeTimer.Stop();
            return true;
        }
        return false;
    }

    public void OnLanguageChanged()
    {
        AccessibleName = Loc.T("Remote assistance");
        _ribbon.AccessibleName = Loc.T("Remote assistance");
        _ribbon.SetTabs(RemoteRibbon.Build(this));
        _ribbon.RefreshState();
        _list.AccessibleName = Loc.T("Remote hosts");
        _list.Invalidate();
        _ribbon.Invalidate();
        LayoutChrome();
    }

    public void ApplyTheme(ThemeMode mode)
    {
        _theme = mode;
        BackColor = ModuleTheme.Ui(ModuleKind.Remote).BgApp;
        _ribbon.Invalidate();
        _list.Invalidate();
    }

    private void LayoutChrome()
    {
        var s = ChromeStyle.Scale(this);
        int w = ClientSize.Width;
        int h = ClientSize.Height;
        if (w <= 0 || h <= 0) return;
        _ribbon.Visible = true;
        int ribbonH = (int)MathF.Ceiling(_ribbon.HeightCss * s);
        _ribbon.SetBounds(0, 0, w, ribbonH);
        _list.Visible = true;
        _list.SetBounds(0, ribbonH, w, Math.Max(10, h - ribbonH));
        _list.BringToFront();
        _ribbon.BringToFront();
        if (_notice.Visible) _notice.BringToFront();
        LayoutNotice();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _refreshTimer.Dispose();
            _noticeTimer.Dispose();
        }
        base.Dispose(disposing);
    }
}
