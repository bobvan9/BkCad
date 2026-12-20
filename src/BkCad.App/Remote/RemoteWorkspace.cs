// REMOTE workspace: lists the signed-in ERP user's own hosts and other users'
// hosts, registers this PC as a host and shows embedded remote desktop
// sessions driven by the BkRemote (RustDesk-based) viewer.

using System.Net.Http;
using BkCad.App.Chrome;
using BkCad.Editor;
using BkCad.Remote;
using Timer = System.Windows.Forms.Timer;

namespace BkCad.App.Remote;

internal sealed class RemoteWorkspace : Panel
{
    private readonly RibbonBar _ribbon;
    private readonly RemoteHostListControl _list;
    private readonly RemoteSessionBar _sessionBar;
    private readonly RemoteViewHost _viewHost;
    private readonly RemoteSessionHost _session = new();
    private readonly Label _notice;
    private readonly Timer _noticeTimer;
    private readonly Timer _refreshTimer;
    private ThemeMode _theme = ThemeMode.System;

    private List<RemoteHostRowDto> _hosts = new();
    private bool _hideOwnHosts;
    private bool _isAdmin;
    private string _server = RemoteDefaults.ServerHost;
    private string _serverKey = RemoteDefaults.ServerKey;
    private string _localRustDeskId = "";
    private bool _loading;
    private string _error = "";
    private bool _busy;
    private bool _registering;
    private bool _inSession;
    private bool _refreshing;
    private bool _refreshAgain;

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

        _sessionBar = new RemoteSessionBar { Visible = false };
        _sessionBar.BackClicked += LeaveSessionView;
        _sessionBar.DisconnectClicked += DisconnectSession;

        _viewHost = new RemoteViewHost { Visible = false };
        _viewHost.NativeHost.Session = _session;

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
            if (Visible && !_inSession && !_registering) Reload();
        };

        Controls.Add(_ribbon);
        Controls.Add(_list);
        Controls.Add(_sessionBar);
        Controls.Add(_viewHost);
        Controls.Add(_notice);
        Resize += (_, _) => LayoutChrome();
        VisibleChanged += (_, _) =>
        {
            if (Visible)
            {
                LayoutChrome();
                _refreshTimer.Start();
            }
            else
            {
                _refreshTimer.Stop();
            }
        };
        ApplyTheme(_theme);
        LayoutChrome();
    }

    public bool HideOwnHosts => _hideOwnHosts;

    public bool Busy => _registering;

    public bool InSession => _inSession;

    /// <summary>Raised when host data or the hide-own preference changed, so the title bar can repaint.</summary>
    public event Action? StateChanged;

    /// <summary>Shows the workspace, reloads the host list and starts the periodic refresh.</summary>
    public void Activate()
    {
        LayoutChrome();
        _refreshTimer.Start();
        Reload();
        _list.Focus();
    }

    public async void Reload()
    {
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
            } while (_refreshAgain && !IsDisposed && Visible);
        }
        finally
        {
            _refreshing = false;
            if (!IsDisposed) _ribbon.RefreshState();
        }
    }

    private async Task RefreshOnceAsync()
    {
        if (_hosts.Count == 0) _loading = true;
        _error = "";
        _list.SetState(_loading, "");
        try
        {
            var reply = await ErpRemoteClient.Shared.GetHostsAsync().ConfigureAwait(true);
            if (IsDisposed) return;
            string localId = await RemoteHostProvisioner.Shared.ResolveLocalRustDeskIdAsync().ConfigureAwait(true);
            if (IsDisposed) return;
            if (localId.Length > 0) _localRustDeskId = localId;
            _hosts = reply.Hosts.ToList();
            _hideOwnHosts = reply.HideOwnHosts;
            _isAdmin = reply.IsAdmin;
            if (RemoteSecrets.IsValidServer(reply.Server)) _server = reply.Server.Trim();
            if (RemoteSecrets.IsValidKey(reply.ServerKey)) _serverKey = reply.ServerKey.Trim();
            _loading = false;
            _error = "";
            _list.SetHosts(_hosts, _hideOwnHosts, _isAdmin, _localRustDeskId);
            _list.SetState(false, "");
            StateChanged?.Invoke();
        }
        catch (RemoteApiException ex)
        {
            if (IsDisposed) return;
            _loading = false;
            _error = ex.Message;
            AppLog.Warn("Remote: could not load the host list: " + ex.Message);
            _list.SetState(false, _error);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
        {
            if (IsDisposed) return;
            _loading = false;
            _error = Loc.T("Could not reach the ERP server. Check the network and try again.");
            AppLog.Warn("Remote: could not load the host list.", ex);
            _list.SetState(false, _error);
        }
    }

    public void ToggleHideOwn() => _ = SetHideOwnAsync(!_hideOwnHosts, manual: true);

    public async Task SetHideOwnAsync(bool hide, bool manual)
    {
        var result = await RemoteHostProvisioner.Shared.SetHideOwnAsync(hide, manual).ConfigureAwait(true);
        if (IsDisposed) return;
        if (result.Ok)
        {
            _hideOwnHosts = result.HideOwnHosts;
            _list.SetHosts(_hosts, _hideOwnHosts, _isAdmin, _localRustDeskId);
            ShowNotice(result.Message);
        }
        else if (result.Message.Length > 0)
        {
            ShowNotice(result.Message);
        }
        _ribbon.RefreshState();
        StateChanged?.Invoke();
    }

    public async void RegisterThisPc()
    {
        if (_registering) return;
        _registering = true;
        _ribbon.RefreshState();
        try
        {
            var result = await RemoteHostProvisioner.Shared.TryProvisionAsync(manual: true).ConfigureAwait(true);
            if (IsDisposed) return;
            if (result != null) ShowNotice(result.Message);
            if (result?.Status == RemoteProvisionStatus.Registered)
            {
                if (result.RustDeskId.Length > 0) _localRustDeskId = result.RustDeskId;
                if (result.HideOwnHosts != _hideOwnHosts)
                {
                    _hideOwnHosts = result.HideOwnHosts;
                    _list.SetHosts(_hosts, _hideOwnHosts, _isAdmin, _localRustDeskId);
                }
                await RefreshOnceAsync().ConfigureAwait(true);
            }
            StateChanged?.Invoke();
        }
        finally
        {
            _registering = false;
            if (!IsDisposed) _ribbon.RefreshState();
        }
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
        int top = _inSession
            ? (int)MathF.Ceiling(RemoteSessionBar.BarH * s) + 10
            : (int)MathF.Ceiling(_ribbon.HeightCss * s) + 10;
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
        _busy = true;
        bool ownPassword = row.IsOwn && RemoteSecrets.IsValidPassword(row.Password);
        var request = new RemoteConnectRequest(
            row.RustDeskId,
            ownPassword ? row.Password : null,
            RequestApproval: !ownPassword,
            _server,
            _serverKey);
        _inSession = true;
        _refreshTimer.Stop();
        _notice.Visible = false;
        _noticeTimer.Stop();
        _sessionBar.SetTitle(Loc.F("Connecting to {0}...", row.Name));
        LayoutChrome();
        try
        {
            var result = await _session.ConnectAsync(request).ConfigureAwait(true);
            if (IsDisposed)
            {
                _session.Disconnect();
                return;
            }
            if (!result.Ok)
            {
                LeaveSessionView();
                ShowNotice(result.Error);
                return;
            }
            _sessionBar.SetTitle(row.IsOwn
                ? Loc.F("{0} ({1})", row.Name, row.RustDeskId)
                : Loc.F("{0} · {1} ({2})", row.OwnerUsername, row.Name, row.RustDeskId));
            _viewHost.Focus();
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>Back to the host list; the remote session stays open in the background.</summary>
    public void LeaveSessionView()
    {
        if (!_inSession) return;
        _inSession = false;
        LayoutChrome();
        _list.Focus();
        if (Visible)
        {
            _refreshTimer.Start();
            Reload();
        }
    }

    public void DisconnectSession()
    {
        _session.Disconnect();
        LeaveSessionView();
    }

    private void EditHost(RemoteHostRowDto row)
    {
        var updated = RemoteHostEditDialog.Show(FindForm(), row, ErpRemoteClient.Shared);
        if (updated != null) Reload();
    }

    /// <summary>Keyboard shortcuts handled by the host window while this workspace is active.</summary>
    public bool HandleKey(Keys keyData)
    {
        if (_inSession)
        {
            if (keyData == Keys.Escape)
            {
                LeaveSessionView();
                return true;
            }
            return false;
        }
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
        _list.AccessibleName = Loc.T("Remote hosts");
        _sessionBar.AccessibleName = Loc.T("Remote session");
        _list.Invalidate();
        _sessionBar.Invalidate();
        _ribbon.Invalidate();
        LayoutChrome();
    }

    public void ApplyTheme(ThemeMode mode)
    {
        _theme = mode;
        BackColor = ModuleTheme.Ui(ModuleKind.Remote).BgApp;
        _ribbon.Invalidate();
        _list.Invalidate();
        _sessionBar.Invalidate();
        _viewHost.Invalidate();
    }

    private void LayoutChrome()
    {
        var s = ChromeStyle.Scale(this);
        int w = ClientSize.Width;
        int h = ClientSize.Height;
        if (w <= 0 || h <= 0) return;
        if (_inSession)
        {
            _ribbon.Visible = false;
            _list.Visible = false;
            int barH = (int)MathF.Ceiling(RemoteSessionBar.BarH * s);
            _sessionBar.Visible = true;
            _sessionBar.SetBounds(0, 0, w, barH);
            _viewHost.Visible = true;
            _viewHost.SetBounds(0, barH, w, Math.Max(10, h - barH));
            _viewHost.BringToFront();
            _sessionBar.BringToFront();
            if (_notice.Visible) _notice.BringToFront();
            LayoutNotice();
            return;
        }
        _sessionBar.Visible = false;
        _viewHost.Visible = false;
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
            _session.Dispose();
        }
        base.Dispose(disposing);
    }
}
