// Notification-area icon: a left click brings the most recent window back;
// the context menu lists the open windows, opens a new one, launches the
// Windows accessory tools and exits the application.

using System.Runtime.InteropServices;
using BkCad.App.Translate;
using BkCad.Editor;

namespace BkCad.App.Chrome;

internal sealed class TrayIcon : IDisposable
{
    private const int WM_APP = 0x8000;
    private const int CallbackMessage = WM_APP + 0x51;
    private const int NIM_ADD = 0x0;
    private const int NIM_MODIFY = 0x1;
    private const int NIM_DELETE = 0x2;
    private const int NIF_MESSAGE = 0x1;
    private const int NIF_ICON = 0x2;
    private const int NIF_TIP = 0x4;
    private const int NIF_INFO = 0x10;
    private const int NIIF_INFO = 0x1;
    private const int WM_LBUTTONUP = 0x0202;
    private const int WM_RBUTTONUP = 0x0205;
    private const int WM_CONTEXTMENU = 0x007B;
    private const int WM_HOTKEY = 0x0312;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public int uID;
        public int uFlags;
        public int uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public int dwState;
        public int dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public int uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public int dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "Shell_NotifyIconW")]
    private static extern bool Shell_NotifyIcon(int message, ref NOTIFYICONDATA data);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private sealed class TrayWindow : Form
    {
        public Action? LeftClick;
        public Action? RightClick;
        public Action? Hotkey;

        public TrayWindow()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Location = new Point(-32000, -32000);
            Size = new Size(1, 1);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x00000080; // WS_EX_TOOLWINDOW
                cp.ExStyle |= 0x08000000; // WS_EX_NOACTIVATE
                return cp;
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == CallbackMessage)
            {
                var ev = (int)((long)m.LParam & 0xFFFF);
                if (ev == WM_LBUTTONUP) LeftClick?.Invoke();
                else if (ev == WM_RBUTTONUP || ev == WM_CONTEXTMENU) RightClick?.Invoke();
                return;
            }
            if (m.Msg == WM_HOTKEY && m.WParam.ToInt32() == ScreenTranslateHotkey.HotkeyId)
            {
                Hotkey?.Invoke();
                return;
            }
            base.WndProc(ref m);
        }
    }

    private readonly TrayWindow _window;
    private readonly Action _onShow, _onNewWindow, _onExit;
    private readonly Func<IReadOnlyList<(string Label, Action Run)>> _windows;
    private IntPtr _hIcon;

    public TrayIcon(Action onShow, Action onNewWindow, Action onExit,
        Func<IReadOnlyList<(string Label, Action Run)>> windows)
    {
        _onShow = onShow;
        _onNewWindow = onNewWindow;
        _onExit = onExit;
        _windows = windows;
        _window = new TrayWindow { LeftClick = _onShow, RightClick = ShowMenu, Hotkey = ScreenTranslator.Start };
        _window.Show();
        // The user-configurable shortcut (default Alt+D) opens the screenshot
        // translator from anywhere; the Options dialog can change it.
        ScreenTranslator.Load();
        ScreenTranslateHotkey.Attach(_window.Handle);
        var icon = AppIcon.Small ?? SystemIcons.Application;
        _hIcon = icon.Handle;
        var data = NewData();
        data.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP;
        data.uCallbackMessage = CallbackMessage;
        data.hIcon = _hIcon;
        data.szTip = "BkCad";
        Shell_NotifyIcon(NIM_ADD, ref data);
    }

    private NOTIFYICONDATA NewData() => new()
    {
        cbSize = Marshal.SizeOf<NOTIFYICONDATA>(),
        hWnd = _window.Handle,
        uID = 1,
        szTip = "",
        szInfo = "",
        szInfoTitle = "",
    };

    private void ShowMenu()
    {
        var items = BuildMenu();
        var pt = Cursor.Position;
        if (pt.X < -10000 || pt.Y < -10000)
        {
            var wa = Screen.PrimaryScreen.WorkingArea;
            pt = new Point(wa.Right - 16, wa.Bottom - 16);
        }
        MenuPopup.ShowMenu(_window, items, new Rectangle(pt.X, pt.Y, 0, 0));
    }

    /// <summary>The tray context menu, rebuilt on every open so the labels and states are current.</summary>
    internal List<MenuItem> BuildMenu()
    {
        var items = new List<MenuItem>
        {
            new() { Label = Loc.T("Show main window"), Action = _onShow },
        };
        var list = _windows();
        if (list.Count > 1)
        {
            items.Add(new MenuItem { Separator = true });
            foreach (var (label, run) in list)
                items.Add(new MenuItem { Label = label, Action = run });
        }
        items.Add(new MenuItem { Separator = true });
        items.Add(new MenuItem { Label = Loc.T("New window..."), Action = _onNewWindow });
        items.Add(new MenuItem { Separator = true });
        items.Add(new MenuItem { Label = Loc.T("Screenshot"), Action = QuickTools.Screenshot });
        items.Add(new MenuItem { Label = Loc.T("Screen translate"), Shortcut = ScreenTranslateHotkey.Current.Format(), Disabled = !ScreenTranslator.Enabled, Action = QuickTools.ScreenTranslate });
        items.Add(new MenuItem { Label = Loc.T("Enable screen translate"), Checked = ScreenTranslator.Enabled, Action = ToggleScreenTranslate });
        items.Add(new MenuItem { Label = Loc.T("Online translation"), Action = OnlineTranslateWindow.ShowWindow });
        items.Add(new MenuItem { Label = Loc.T("Notepad"), Action = QuickTools.Notepad });
        items.Add(new MenuItem { Label = Loc.T("Calculator"), Action = QuickTools.Calculator });
        items.Add(new MenuItem { Separator = true });
        items.Add(new MenuItem { Label = Loc.T("Exit"), Action = _onExit });
        return items;
    }

    internal void ToggleScreenTranslate()
    {
        var enable = !ScreenTranslator.Enabled;
        if (!ScreenTranslator.SetEnabled(enable) && enable)
        {
            ShowBalloon(string.Format(
                Loc.T("The screen translate shortcut {0} is already in use by another application. Change it in Options."),
                ScreenTranslateHotkey.Current.Format()));
        }
    }

    /// <summary>Refreshes the menu labels for the current UI language (the menu is built on demand).</summary>
    public void ApplyLanguage()
    {
    }

    public void ShowHint() =>
        ShowBalloon(Loc.T("BkCad is still running in the notification area. Right-click the tray icon to exit."));

    private void ShowBalloon(string text)
    {
        var data = NewData();
        data.uFlags = NIF_INFO;
        data.szInfoTitle = "BkCad";
        data.szInfo = text.Length >= 250 ? text[..250] : text;
        data.dwInfoFlags = NIIF_INFO;
        data.uVersion = 0;
        Shell_NotifyIcon(NIM_MODIFY, ref data);
    }

    public void Dispose()
    {
        ScreenTranslateHotkey.Detach();
        var data = NewData();
        Shell_NotifyIcon(NIM_DELETE, ref data);
        try
        {
            if (!_window.IsDisposed) _window.Dispose();
        }
        catch
        {
            // ignore
        }
        _hIcon = IntPtr.Zero;
    }
}
