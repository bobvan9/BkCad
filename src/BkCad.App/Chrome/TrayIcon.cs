// Notification-area icon: a left click opens the configured target (by default
// the most recent window); the context menu offers the workspaces, the open
// windows, the Windows accessory tools and Exit.

using System.ComponentModel;
using System.Runtime.InteropServices;
using BkCad.App.Remote;
using BkCad.App.Roam;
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
    private const int WM_LBUTTONDBLCLK = 0x0203;
    private const int WM_RBUTTONUP = 0x0205;
    private const int WM_CONTEXTMENU = 0x007B;
    private const int WM_HOTKEY = 0x0312;
    private const int WM_TIMER = 0x0113;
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

    [DllImport("user32.dll", SetLastError = true)]
    private static extern UIntPtr SetTimer(IntPtr hWnd, UIntPtr nIDEvent, uint uElapse, IntPtr lpTimerFunc);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool KillTimer(IntPtr hWnd, UIntPtr uIDEvent);

    [DllImport("user32.dll")]
    private static extern uint GetDoubleClickTime();

    // A hidden top-level message sink: no WS_VISIBLE and WS_EX_NOACTIVATE from birth, so the
    // window manager never hands it the foreground when another window minimizes.
    private sealed class TrayWindow : IDisposable
    {
        private static readonly WndProcDelegate WindowProcCallback = WindowProc;
        private static readonly object ClassLock = new();
        private static bool _classRegistered;
        private static readonly int TaskbarCreatedMessage = RegisterWindowMessage("TaskbarCreated");
        private static readonly UIntPtr ClickTimerId = new(1);

        private GCHandle _self;
        private bool _singleClickPending;
        private bool _suppressNextUp;

        public Action? LeftClick;
        public Action? DoubleClick;
        public Func<bool>? DelaySingleClick;
        public Action? RightClick;
        public Action? Hotkey;
        public Action? WindowHotkey;
        public Action? CaptureHotkey;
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

        private bool HasDelayedSingleClick => DelaySingleClick?.Invoke() ?? false;

        private void CancelPendingSingle()
        {
            if (_singleClickPending)
            {
                _singleClickPending = false;
                KillTimer(Handle, ClickTimerId);
            }
        }

        private IntPtr Dispatch(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam)
        {
            if (msg == CallbackMessage)
            {
                var ev = (int)((long)lParam & 0xFFFF);
                if (ev == WM_LBUTTONUP)
                {
                    if (_suppressNextUp)
                    {
                        _suppressNextUp = false;
                    }
                    else if (HasDelayedSingleClick)
                    {
                        // Give the shell's double-click callback a chance to arrive first.
                        _singleClickPending = true;
                        if (SetTimer(hwnd, ClickTimerId, Math.Max(1u, GetDoubleClickTime()), IntPtr.Zero) == UIntPtr.Zero)
                        {
                            _singleClickPending = false;
                            LeftClick?.Invoke();
                        }
                    }
                    else
                    {
                        LeftClick?.Invoke();
                    }
                }
                else if (ev == WM_LBUTTONDBLCLK)
                {
                    var pending = _singleClickPending;
                    CancelPendingSingle();
                    _suppressNextUp = true;
                    if (pending) DoubleClick?.Invoke();
                }
                else if (ev == WM_RBUTTONUP || ev == WM_CONTEXTMENU)
                {
                    CancelPendingSingle();
                    RightClick?.Invoke();
                }
                return IntPtr.Zero;
            }
            if (msg == WM_TIMER && (UIntPtr)wParam == ClickTimerId)
            {
                KillTimer(hwnd, ClickTimerId);
                if (_singleClickPending)
                {
                    _singleClickPending = false;
                    LeftClick?.Invoke();
                }
                return IntPtr.Zero;
            }
            if (msg == WM_HOTKEY && wParam.ToInt32() == ScreenTranslateHotkey.HotkeyId)
            {
                Hotkey?.Invoke();
                return IntPtr.Zero;
            }
            if (msg == WM_HOTKEY && wParam.ToInt32() == TranslateWindowHotkey.HotkeyId)
            {
                WindowHotkey?.Invoke();
                return IntPtr.Zero;
            }
            if (msg == WM_HOTKEY && wParam.ToInt32() == ScreenshotHotkey.HotkeyId)
            {
                CaptureHotkey?.Invoke();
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
                CancelPendingSingle();
                DestroyWindow(Handle);
                Handle = IntPtr.Zero;
            }
            if (_self.IsAllocated) _self.Free();
        }
    }

    private static readonly Color BrandBlue = UiTheme.Hex("#1f6feb");
    private static readonly Color ShotColor = UiTheme.Hex("#0d9488");
    private static readonly Color TranslateColor = UiTheme.Hex("#8b5cf6");
    private static readonly Color NotepadColor = UiTheme.Hex("#c9780a");
    private static readonly Color CalculatorColor = UiTheme.Hex("#d6467f");

    private readonly TrayWindow _window;
    private readonly Action _onRecent, _onMain, _onCloseTabs, _onExit;
    private readonly Action<ModuleKind> _onWorkspace;
    private readonly Func<IReadOnlyList<(string Label, Action Run)>> _windows;
    private readonly Func<ModuleKind?> _activeModule;
    private readonly Func<bool> _mainDiffersFromRecent;
    private readonly Action? _onSettings;
    private readonly Icon _baseIcon;
    private readonly IntPtr _baseHIcon;
    private IntPtr _hIcon;
    private IntPtr _badgeHIcon;
    private int _unreadCount;
    private bool _iconAdded;
    private bool _disposed;

    public TrayIcon(Action onRecent, Action onMain, Action onCloseTabs, Action<ModuleKind> onWorkspace, Action onExit,
        Func<IReadOnlyList<(string Label, Action Run)>> windows, Func<ModuleKind?>? activeModule = null,
        Func<bool>? mainDiffersFromRecent = null, Action? onSettings = null)
    {
        _onRecent = onRecent;
        _onMain = onMain;
        _onCloseTabs = onCloseTabs;
        _onWorkspace = onWorkspace;
        _onExit = onExit;
        _windows = windows;
        _activeModule = activeModule ?? (() => null);
        _mainDiffersFromRecent = mainDiffersFromRecent ?? (() => false);
        _onSettings = onSettings;
        _window = new TrayWindow
        {
            LeftClick = OpenSingleClickTarget,
            DoubleClick = OpenDoubleClickTarget,
            DelaySingleClick = SingleClickNeedsDelay,
            RightClick = ShowMenu,
            Hotkey = ScreenTranslator.StartFromHotkey,
            WindowHotkey = ScreenTranslator.OpenWindowFromHotkey,
            CaptureHotkey = QuickTools.Screenshot,
        };
        // The shell broadcasts TaskbarCreated after an Explorer restart; add the icon again.
        _window.TaskbarCreated = () => AddIcon();
        // The user-configurable shortcuts (default Alt+D / Alt+E) start the
        // translators from anywhere; the Options dialog can change them.
        ScreenTranslator.Load();
        ScreenTranslateHotkey.Attach(_window.Handle);
        TranslateWindowHotkey.Attach(_window.Handle);
        ScreenshotHotkey.Attach(_window.Handle);
        _baseIcon = AppIcon.Tray ?? AppIcon.Small ?? SystemIcons.Application;
        _baseHIcon = _baseIcon.Handle;
        _hIcon = _baseHIcon;
        AddIcon();
    }

    /// <summary>Shows the unread count on the tray icon; 0 restores the plain icon.</summary>
    public void SetUnreadCount(int count)
    {
        if (_disposed) return;
        count = Math.Max(0, count);
        if (_unreadCount == count) return;
        _unreadCount = count;
        ApplyUnreadIcon();
    }

    private void ApplyUnreadIcon()
    {
        var badge = IntPtr.Zero;
        if (_unreadCount > 0)
        {
            try
            {
                var size = Math.Max(16, (int)Math.Round(16 * Win32Screen.SystemScale()));
                badge = TrayBadgeIcon.CreateHandle(_baseIcon, size, _unreadCount);
            }
            catch (Exception ex)
            {
                AppLog.Warn("Tray unread badge icon could not be created.", ex);
            }
        }
        var previous = _badgeHIcon;
        _badgeHIcon = badge;
        _hIcon = badge != IntPtr.Zero ? badge : _baseHIcon;
        var data = NewData();
        data.uFlags = NIF_ICON;
        data.hIcon = _hIcon;
        if (!Shell_NotifyIcon(NIM_MODIFY, ref data))
            AddIcon();
        if (previous != IntPtr.Zero) DestroyIcon(previous);
    }

    private void OpenSingleClickTarget()
    {
        var target = TraySingleClick.ResolveTarget();
        switch (target)
        {
            case TraySingleClickTarget.RecentWindow:
                _onRecent();
                break;
            case TraySingleClickTarget.MainWindow:
                _onMain();
                break;
            default:
                if (TraySingleClick.WorkspaceOf(target) is { } kind) _onWorkspace(kind);
                break;
        }
    }

    private void OpenDoubleClickTarget()
    {
        if (TrayDoubleClick.ResolveTarget() is { } kind) _onWorkspace(kind);
        else _onMain();
    }

    private bool SingleClickNeedsDelay() =>
        TraySingleClick.NeedsDelay(TraySingleClick.ResolveTarget(), TrayDoubleClick.ResolveTarget(), _mainDiffersFromRecent());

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
        MenuPopup.ShowMenu(null, items, new Rectangle(pt.X, pt.Y, 0, 0), layout: MenuLayout.Tray,
            onSettings: _onSettings);
    }

    /// <summary>The tray context menu, rebuilt on every open so the labels and states are current.</summary>
    internal List<MenuItem> BuildMenu() =>
        BuildMenuItems(_onMain, _onCloseTabs, _onWorkspace, _onExit, _windows(),
            AccessoryItems(QuickTools.ScreenTranslate, OnlineTranslateWindow.ShowWindow), _activeModule());

    internal static List<MenuItem> BuildMenuItems(Action onMain, Action onCloseTabs, Action<ModuleKind> onWorkspace, Action onExit,
        IReadOnlyList<(string Label, Action Run)> windows, IReadOnlyList<MenuItem> accessories,
        ModuleKind? activeModule = null)
    {
        var items = new List<MenuItem>
        {
            new() { Label = Loc.T("Show main window"), Icon = MenuIcon.FromName("home"), Accent = BrandBlue, Action = onMain },
            new() { Label = Loc.T("Close all tabs"), Icon = MenuIcon.FromName("x"), Action = onCloseTabs },
        };
        if (windows.Count > 1)
        {
            items.Add(new MenuItem { Separator = true });
            items.Add(new MenuItem { Header = Loc.T("Open windows") });
            foreach (var (label, run) in windows)
                items.Add(new MenuItem { Label = label, Icon = MenuIcon.FromName("app-window"), Action = run });
        }
        var workspaces = WorkspaceItems(onWorkspace, activeModule);
        if (workspaces.Count > 0)
        {
            items.Add(new MenuItem { Separator = true });
            items.Add(new MenuItem { Header = Loc.T("Workspaces") });
            items.AddRange(workspaces);
        }
        if (accessories.Count > 0)
        {
            items.Add(new MenuItem { Separator = true });
            items.Add(new MenuItem { Header = Loc.T("Tools") });
            items.AddRange(accessories);
        }
        items.Add(new MenuItem { Separator = true });
        items.Add(new MenuItem { Label = Loc.T("Exit"), Icon = MenuIcon.FromName("log-out"), Danger = true, Action = onExit });
        return items;
    }

    /// <summary>The workspace tiles, in the title bar's order; the switched-off modules are left out.</summary>
    internal static List<MenuItem> WorkspaceItems(Action<ModuleKind> onWorkspace, ModuleKind? activeModule = null)
    {
        var items = new List<MenuItem>();
        void Add(ModuleKind kind, string label, string icon, AppModule? module)
        {
            if (module is { } m && !AppModules.IsEnabled(m)) return;
            items.Add(new MenuItem
            {
                Label = label,
                Icon = MenuIcon.FromName(icon),
                Module = kind,
                Checked = activeModule == kind,
                Action = () => onWorkspace(kind),
            });
        }
        Add(ModuleKind.Erp, "ERP", "monitor", AppModule.Erp);
        Add(ModuleKind.Mail, "MAIL", "mail", AppModule.Mail);
        Add(ModuleKind.Pdf, "PDF", "file-text", AppModule.Pdf);
        Add(ModuleKind.Pic, "PIC", "image", AppModule.Pic);
        Add(ModuleKind.TwoD, "2D", "pencil", null);
        if (RemoteComponent.IsInstalled) Add(ModuleKind.Remote, "REMOTE", "app-window", AppModule.Remote);
        return items;
    }

    /// <summary>The tool entries of the tray menu; only switched-on tools appear, and the translate tools also need the translate module.</summary>
    internal static List<MenuItem> AccessoryItems(Action translate, Action onlineTranslate)
    {
        var items = new List<MenuItem>();
        if (TrayTools.IsEnabled(TrayTool.Screenshot))
            items.Add(new MenuItem
            {
                Label = Loc.T("Screenshot"),
                Icon = MenuIcon.FromName("screenshot"),
                Accent = ShotColor,
                Shortcut = ScreenshotHotkey.Current.Format(),
                Action = QuickTools.Screenshot,
            });
        var translateModule = AppModules.IsEnabled(AppModule.Translate) && TranslateAccess.IsAllowed;
        var connected = ErpSessionUi.Connected;
        var translateHint = connected ? null : ErpSessionUi.TranslationHint;
        if (translateModule && (connected ? ScreenTranslator.Enabled : ScreenTranslator.EnabledByUser))
            items.Add(new MenuItem
            {
                Label = Loc.T("Screen translate"),
                Icon = MenuIcon.FromName("languages"),
                Accent = TranslateColor,
                Shortcut = connected ? ScreenTranslateHotkey.Current.Format() : "",
                Disabled = !connected,
                Hint = translateHint,
                Action = translate,
            });
        if (translateModule && TrayTools.IsEnabled(TrayTool.OnlineTranslate))
            items.Add(new MenuItem
            {
                Label = Loc.T("Online translation"),
                Icon = MenuIcon.FromName("type"),
                Accent = TranslateColor,
                Shortcut = connected && ScreenTranslator.Enabled ? TranslateWindowHotkey.Current.Format() : "",
                Disabled = !connected,
                Hint = translateHint,
                Action = onlineTranslate,
            });
        if (TrayTools.IsEnabled(TrayTool.Notepad))
            items.Add(new MenuItem { Label = Loc.T("Notepad"), Icon = MenuIcon.FromName("file-text"), Accent = NotepadColor, Action = QuickTools.Notepad });
        if (TrayTools.IsEnabled(TrayTool.Calculator))
            items.Add(new MenuItem { Label = Loc.T("Calculator"), Icon = MenuIcon.FromName("calculator"), Accent = CalculatorColor, Action = QuickTools.Calculator });
        return items;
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
        if (_disposed) return;
        _disposed = true;
        ScreenTranslateHotkey.Detach();
        TranslateWindowHotkey.Detach();
        ScreenshotHotkey.Detach();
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
        var badge = _badgeHIcon;
        _badgeHIcon = IntPtr.Zero;
        if (badge != IntPtr.Zero) DestroyIcon(badge);
        _unreadCount = 0;
    }
}
