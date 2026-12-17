// Notification-area icon: a left click brings the most recent window back;
// the context menu lists the open windows, opens a new one, launches the
// Windows accessory tools and exits the application.

using BkCad.Editor;

namespace BkCad.App.Chrome;

internal sealed class TrayIcon : IDisposable
{
    private readonly NotifyIcon _icon;
    private readonly ContextMenuStrip _menu;
    private readonly ToolStripMenuItem _show, _newWindow, _shot, _notepad, _calc, _exit;
    private readonly ToolStripSeparator _windowSep;
    private readonly List<ToolStripItem> _windowItems = new();
    private readonly Action _onShow, _onNewWindow, _onExit;
    private readonly Func<IReadOnlyList<(string Label, Action Run)>> _windows;

    public TrayIcon(Action onShow, Action onNewWindow, Action onExit,
        Func<IReadOnlyList<(string Label, Action Run)>> windows)
    {
        _onShow = onShow;
        _onNewWindow = onNewWindow;
        _onExit = onExit;
        _windows = windows;
        _menu = new ContextMenuStrip { ShowImageMargin = false, ShowCheckMargin = false };
        _show = Item();
        _windowSep = new ToolStripSeparator { Visible = false };
        _newWindow = Item();
        _shot = Item();
        _notepad = Item();
        _calc = Item();
        _exit = Item();
        _show.Click += (_, _) => _onShow();
        _newWindow.Click += (_, _) => _onNewWindow();
        _shot.Click += (_, _) => QuickTools.Screenshot();
        _notepad.Click += (_, _) => QuickTools.Notepad();
        _calc.Click += (_, _) => QuickTools.Calculator();
        _exit.Click += (_, _) => _onExit();
        _menu.Items.AddRange(new ToolStripItem[]
        {
            _show,
            _windowSep,
            _newWindow,
            new ToolStripSeparator(),
            _shot, _notepad, _calc,
            new ToolStripSeparator(),
            _exit,
        });
        _menu.Opening += (_, _) => FillWindows();
        _icon = new NotifyIcon
        {
            Icon = AppIcon.Small ?? SystemIcons.Application,
            Text = "BkCad",
            ContextMenuStrip = _menu,
            Visible = true,
        };
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) _onShow();
        };
        ApplyLanguage();
        _show.Font = new Font(_menu.Font, FontStyle.Bold);
    }

    /// <summary>Lists the open windows above "New window..." while there is more than one.</summary>
    private void FillWindows()
    {
        foreach (var item in _windowItems)
        {
            _menu.Items.Remove(item);
            item.Dispose();
        }
        _windowItems.Clear();
        var list = _windows();
        _windowSep.Visible = list.Count > 1;
        if (list.Count < 2) return;
        var at = _menu.Items.IndexOf(_windowSep) + 1;
        foreach (var (label, run) in list)
        {
            var item = new ToolStripMenuItem(label);
            item.Click += (_, _) => run();
            _windowItems.Add(item);
            _menu.Items.Insert(at++, item);
        }
    }

    /// <summary>Refreshes the menu labels for the current UI language.</summary>
    public void ApplyLanguage()
    {
        _show.Text = Loc.T("Show main window");
        _newWindow.Text = Loc.T("New window...");
        _shot.Text = Loc.T("Screenshot");
        _notepad.Text = Loc.T("Notepad");
        _calc.Text = Loc.T("Calculator");
        _exit.Text = Loc.T("Exit");
    }

    public void ShowHint()
    {
        _icon.ShowBalloonTip(2500, "BkCad",
            Loc.T("BkCad is still running in the notification area. Right-click the tray icon to exit."),
            ToolTipIcon.Info);
    }

    private static ToolStripMenuItem Item() => new();

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        _menu.Dispose();
    }
}
