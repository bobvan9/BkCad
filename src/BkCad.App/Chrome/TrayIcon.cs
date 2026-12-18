// Notification-area icon: a left click brings the most recent window back;
// the context menu lists the open windows, opens a new one, launches the
// Windows accessory tools and exits the application.

using System.ComponentModel;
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
    private const int WS_POPUP = unchecked((int)0x80000000);
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int GWLP_USERDATA = -21;
    private const string TrayWindowClass = "BkCadTrayMessageWindow";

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

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public int cbSize;
        public int style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string? lpszClassName;
        public IntPtr hIconSm;
    }

    private delegate IntPtr WndProcDelegate(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? moduleName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "RegisterClassExW")]
    private static extern ushort RegisterClassEx(ref WNDCLASSEX windowClass);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateWindowExW")]
    private static extern IntPtr CreateWindowEx(int exStyle, string className, string windowName, int style,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll", EntryPoint = "DefWindowProcW")]
    private static extern IntPtr DefWindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);

    [DllImport("user32.dll", SetLastError = true, EntryPoint = "RegisterWindowMessageW", CharSet = CharSet.Unicode)]
    private static extern int RegisterWindowMessage(string message);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "Shell_NotifyIconW", SetLastError = true)]
    private static extern bool Shell_NotifyIcon(int message, ref NOTIFYICONDATA data);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    // A hidden top-level message sink: no WS_VISIBLE and WS_EX_NOACTIVATE from birth, so the
    // window manager never hands it the foreground when another window minimizes.
    private sealed class TrayWindow : IDisposable
    {
        private static readonly WndProcDelegate WindowProcCallback = WindowProc;
        private static readonly object ClassLock = new();
        private static bool _classRegistered;
        private static readonly int TaskbarCreatedMessage = RegisterWindowMessage("TaskbarCreated");

        private GCHandle _self;

        public Action? LeftClick;
        public Action? RightClick;
        public Action? Hotkey;
        public Action? TaskbarCreated;
        public IntPtr Handle { get; private set; }

        public TrayWindow()
        {
            EnsureClassRegistered();
            Handle = CreateWindowEx(WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE, TrayWindowClass, "BkCad", WS_POPUP,
                0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, GetModuleHandleW(null), IntPtr.Zero);
            if (Handle == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not create the tray message window.");
            _self = GCHandle.Alloc(this);
            SetWindowLongPtr(Handle, GWLP_USERDATA, GCHandle.ToIntPtr(_self));
        }

        private static void EnsureClassRegistered()
        {
            if (_classRegistered) return;
            lock (ClassLock)
            {
                if (_classRegistered) return;
                var wc = new WNDCLASSEX
                {
                    cbSize = Marshal.SizeOf<WNDCLASSEX>(),
                    lpfnWndProc = Marshal.GetFunctionPointerForDelegate(WindowProcCallback),
                    hInstance = GetModuleHandleW(null),
                    lpszClassName = TrayWindowClass,
                };
                if (RegisterClassEx(ref wc) == 0)
                {
                    var error = Marshal.GetLastPInvokeError();
                    const int ErrorClassAlreadyExists = 1410;
                    if (error != ErrorClassAlreadyExists)
                        throw new Win32Exception(error, "Could not register the tray message window class.");
                }
                _classRegistered = true;
            }
        }

        private static IntPtr WindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam)
        {
            var user = GetWindowLongPtr(hwnd, GWLP_USERDATA);
            if (user != IntPtr.Zero && GCHandle.FromIntPtr(user).Target is TrayWindow window)
                return window.Dispatch(hwnd, msg, wParam, lParam);
            return DefWindowProc(hwnd, msg, wParam, lParam);
        }

        private IntPtr Dispatch(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam)
        {
            if (msg == CallbackMessage)
            {
                var ev = (int)((long)lParam & 0xFFFF);
                if (ev == WM_LBUTTONUP) LeftClick?.Invoke();
                else if (ev == WM_RBUTTONUP || ev == WM_CONTEXTMENU) RightClick?.Invoke();
                return IntPtr.Zero;
            }
            if (msg == WM_HOTKEY && wParam.ToInt32() == ScreenTranslateHotkey.HotkeyId)
            {
                Hotkey?.Invoke();
                return IntPtr.Zero;
            }
            if (TaskbarCreatedMessage != 0 && (uint)msg == (uint)TaskbarCreatedMessage)
            {
                TaskbarCreated?.Invoke();
                return IntPtr.Zero;
            }
            return DefWindowProc(hwnd, msg, wParam, lParam);
        }

        public void Dispose()
        {
            if (Handle != IntPtr.Zero)
            {
                DestroyWindow(Handle);
                Handle = IntPtr.Zero;
            }
            if (_self.IsAllocated) _self.Free();
        }
    }

    private readonly TrayWindow _window;
    private readonly Action _onShow, _onNewWindow, _onExit;
    private readonly Func<IReadOnlyList<(string Label, Action Run)>> _windows;
    private IntPtr _hIcon;
    private bool _iconAdded;

    public TrayIcon(Action onShow, Action onNewWindow, Action onExit,
        Func<IReadOnlyList<(string Label, Action Run)>> windows)
    {
        _onShow = onShow;
        _onNewWindow = onNewWindow;
        _onExit = onExit;
        _windows = windows;
        _window = new TrayWindow { LeftClick = _onShow, RightClick = ShowMenu, Hotkey = ScreenTranslator.Start };
        // The shell broadcasts TaskbarCreated after an Explorer restart; add the icon again.
        _window.TaskbarCreated = () => AddIcon();
        // The user-configurable shortcut (default Alt+D) opens the screenshot
        // translator from anywhere; the Options dialog can change it.
        ScreenTranslator.Load();
        ScreenTranslateHotkey.Attach(_window.Handle);
        var icon = AppIcon.Small ?? SystemIcons.Application;
        _hIcon = icon.Handle;
        AddIcon();
    }

    private bool AddIcon()
    {
        var data = NewData();
        data.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP;
        data.uCallbackMessage = CallbackMessage;
        data.hIcon = _hIcon;
        data.szTip = "BkCad";
        _iconAdded = Shell_NotifyIcon(NIM_ADD, ref data);
        if (!_iconAdded)
            AppLog.Warn($"Tray icon could not be added (Win32 error {Marshal.GetLastPInvokeError()}).");
        return _iconAdded;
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
        MenuPopup.ShowMenu(null, items, new Rectangle(pt.X, pt.Y, 0, 0));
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
        items.AddRange(AccessoryItems(QuickTools.ScreenTranslate, ToggleScreenTranslate, OnlineTranslateWindow.ShowWindow));
        items.Add(new MenuItem { Separator = true });
        items.Add(new MenuItem { Label = Loc.T("Exit"), Action = _onExit });
        return items;
    }

    /// <summary>The tool entries of the tray menu; the translate entries exist only while the translate module is on.</summary>
    internal static List<MenuItem> AccessoryItems(Action translate, Action toggleTranslate, Action onlineTranslate)
    {
        var items = new List<MenuItem>
        {
            new() { Label = Loc.T("Screenshot"), Action = QuickTools.Screenshot },
        };
        if (AppModules.IsEnabled(AppModule.Translate))
        {
            items.Add(new MenuItem { Label = Loc.T("Screen translate"), Shortcut = ScreenTranslateHotkey.Current.Format(), Disabled = !ScreenTranslator.Enabled, Action = translate });
            items.Add(new MenuItem { Label = Loc.T("Enable screen translate"), Checked = ScreenTranslator.Enabled, Action = toggleTranslate });
            items.Add(new MenuItem { Label = Loc.T("Online translation"), Action = onlineTranslate });
        }
        items.Add(new MenuItem { Label = Loc.T("Notepad"), Action = QuickTools.Notepad });
        items.Add(new MenuItem { Label = Loc.T("Calculator"), Action = QuickTools.Calculator });
        return items;
    }

    internal void ToggleScreenTranslate()
    {
        if (!AppModules.IsEnabled(AppModule.Translate)) return;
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
        if (!Shell_NotifyIcon(NIM_MODIFY, ref data))
        {
            // The icon may be gone after an Explorer restart: re-add it, then show the balloon.
            AddIcon();
            Shell_NotifyIcon(NIM_MODIFY, ref data);
        }
    }

    public void Dispose()
    {
        ScreenTranslateHotkey.Detach();
        var data = NewData();
        if (_iconAdded && !Shell_NotifyIcon(NIM_DELETE, ref data))
            AppLog.Warn($"Tray icon could not be removed (Win32 error {Marshal.GetLastPInvokeError()}).");
        _iconAdded = false;
        try
        {
            _window.Dispose();
        }
        catch (Exception ex)
        {
            AppLog.Warn("Tray message window could not be destroyed.", ex);
        }
        _hIcon = IntPtr.Zero;
    }
}
