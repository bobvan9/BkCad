// Standalone window for confirming recognized dimensions: it hosts the shared confirmation page
// full-window so the drawing preview can be resized and maximized. The page reads its snapshot
// through the PDF transfer bridge, saves through the native save dialog, and closes on request.

using System.Text.Json;
using System.Text.Json.Nodes;
using BkCad.App.Chrome;
using BkCad.App.Roam;
using BkCad.App.Translate;
using BkCad.Editor;
using Microsoft.Web.WebView2.Core;
using AppThemeMode = BkCad.App.Chrome.ThemeMode;
using MenuItem = BkCad.App.Chrome.MenuItem;

namespace BkCad.App.Pdf;

internal sealed class DimensionWindow : Form, ITitleHost
{
    private static readonly object Gate = new();
    private static readonly List<DimensionWindow> Windows = new();
    private static readonly JsonSerializerOptions BridgeJson = new(JsonSerializerDefaults.Web);

    private readonly Form? _owner;
    private readonly string? _token;
    private readonly string _url;
    private readonly TitleBarControl _title;
    private readonly RibbonBar _ribbon;
    private readonly Panel _content;
    private readonly PdfWebView _webView;
    private readonly Label _fallback;
    private readonly PdfSaveHost _saveHost;
    private AppThemeMode _theme = ThemeManager.Mode;
    private string? _filePath;
    private string _docTitle;
    private bool _started;
    private bool _dirty;
    private bool _saved;
    private bool _pageReady;
    private bool _busy;
    private bool _addingNumber;
    private bool _autoNumber = true;
    private int _startNumber = 2;
    private int _increment = 1;
    private bool _allSelected;
    private int _totalCount;
    private bool _canZoomIn;
    private bool _canZoomOut;
    private bool _canFitWidth;
    private bool _canUndo;
    private bool _canRedo;
    private bool _allowClose;
    private bool _closePrompting;
    private TaskCompletionSource<bool>? _saveWait;
    private Dictionary<ModuleShortcutAction, HotkeyGesture> _shortcuts = LoadPdfShortcuts();

    private DimensionWindow(Form? owner, string? token, string? filePath)
    {
        _owner = owner;
        _token = token;
        _filePath = filePath;
        _url = filePath != null
            ? $"https://{PdfWorkspace.VirtualHost}/dimension.html?mode=file"
            : $"https://{PdfWorkspace.VirtualHost}/dimension.html?token={Uri.EscapeDataString(token ?? "")}";
        _docTitle = filePath != null ? Path.GetFileName(filePath) : Loc.T("Confirm recognized dimensions");
        Text = _docTitle;
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = true;
        MinimizeBox = true;
        StartPosition = FormStartPosition.Manual;
        var targetScreen = owner != null ? Screen.FromControl(owner) : Screen.PrimaryScreen;
        var area = targetScreen.WorkingArea;
        MinimumSize = MinimumSizeFor(area);
        var (bounds, maximized) = InitialBoundsFor(
            targetScreen.Bounds, area, AppStore.LoadStartupWindow());
        Bounds = bounds;
        if (maximized) WindowState = FormWindowState.Maximized;
        var theme = ModuleTheme.Ui(ModuleKind.Pdf);
        BackColor = theme.BgApp;
        if (owner?.Icon is { } icon) Icon = icon;
        _title = new TitleBarControl(this, standalone: true, modeName: "BK2D", module: ModuleKind.Pdf)
        {
            AccessibleName = Loc.T("Dimension editor tools"),
        };
        _title.SetTitle(_docTitle, false);
        _ribbon = new RibbonBar
        {
            AccessibleName = Loc.T("Dimension editor tools"),
            Theme = static () => ModuleTheme.Ui(ModuleKind.Pdf),
        };
        _ribbon.SetTabs(BuildRibbonTabs());
        _ribbon.HeightChanged += ArrangeChrome;
        _webView = new PdfWebView { Dock = DockStyle.Fill, DefaultBackgroundColor = theme.BgApp };
        _fallback = new Label
        {
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleCenter,
            Visible = false,
            Padding = new Padding(32),
        };
        _content = new Panel { BackColor = theme.BgApp };
        _content.Controls.Add(_webView);
        _content.Controls.Add(_fallback);
        Controls.Add(_content);
        Controls.Add(_ribbon);
        Controls.Add(_title);
        Load += (_, _) => ArrangeChrome();
        Resize += (_, _) => ArrangeChrome();
        DpiChanged += (_, _) => ArrangeChrome();
        _saveHost = new PdfSaveHost(() => this);
        ThemeManager.Changed += OnThemeChanged;
        ApplyTheme(ThemeManager.Mode);
        ArrangeChrome();
        lock (Gate) Windows.Add(this);
        Shown += async (_, _) => await StartAsync();
    }

    internal const int MinimumWidth = 800;
    internal const int MinimumHeight = 500;

    internal static Size MinimumSizeFor(Rectangle workingArea) => new(
        Math.Min(workingArea.Width, MinimumWidth),
        Math.Min(workingArea.Height, MinimumHeight));

    internal static (Rectangle Bounds, bool Maximized) InitialBoundsFor(
        Rectangle screen, Rectangle workingArea, StartupWindowSettings? settings = null)
    {
        var (size, maximized) = MainForm.InitialWindowFor(screen, MinimumSizeFor(workingArea), settings);
        if (maximized) return (workingArea, true);
        var x = Math.Clamp(workingArea.Left + (workingArea.Width - size.Width) / 2,
            workingArea.Left, Math.Max(workingArea.Left, workingArea.Right - size.Width));
        var y = Math.Clamp(workingArea.Top + (workingArea.Height - size.Height) / 2,
            workingArea.Top, Math.Max(workingArea.Top, workingArea.Bottom - size.Height));
        return (new Rectangle(x, y, size.Width, size.Height), false);
    }

    public static void Open(Form? owner, string token) =>
        ShowWindow(new DimensionWindow(owner, token, null));

    internal static bool OpenFile(Form? owner, string path)
    {
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException
            or System.Security.SecurityException)
        {
            return false;
        }
        if (ActivatePath(fullPath)) return true;
        ShowWindow(new DimensionWindow(owner, null, fullPath));
        return true;
    }

    private static void ShowWindow(DimensionWindow window)
    {
        try
        {
            // Show as an independent top-level window: an owned window always stays above its
            // owner, which would cover the main window when the tray opens another workspace.
            window.Show();
        }
        catch
        {
            window.Dispose();
            throw;
        }
    }

    private static DimensionWindow[] Snapshot()
    {
        lock (Gate) return Windows.ToArray();
    }

    private static Dictionary<ModuleShortcutAction, HotkeyGesture> LoadPdfShortcuts() =>
        ModuleShortcuts.Normalize(ModuleKind.Pdf, AppStore.LoadModuleShortcuts()[ModuleKind.Pdf]);

    internal static void ApplyShortcutsAll(IReadOnlyDictionary<ModuleShortcutAction, HotkeyGesture> shortcuts)
    {
        var normalized = ModuleShortcuts.Normalize(ModuleKind.Pdf, shortcuts);
        foreach (var window in Snapshot())
        {
            if (window.IsDisposed) continue;
            void Apply()
            {
                if (window.IsDisposed) return;
                window._shortcuts = normalized;
                window.PostShortcuts();
                window._title.Invalidate();
                window._ribbon.RefreshState();
            }
            if (window.InvokeRequired)
            {
                try { window.BeginInvoke(Apply); }
                catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or OperationCanceledException)
                {
                    // The window is already closing.
                }
            }
            else
            {
                Apply();
            }
        }
    }

    /// <summary>Whether any dimension window has unsaved changes.</summary>
    internal static bool AnyDirty => Snapshot().Any(window => !window.IsDisposed && window._dirty);

    /// <summary>Brings the dimension window showing <paramref name="path"/> forward; false when none has it.</summary>
    internal static bool ActivatePath(string path)
    {
        string fullPath;
        if (!PdfWorkspace.TryGetLocalFilePath(path, out fullPath))
        {
            try { fullPath = Path.GetFullPath(path); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException
                or System.Security.SecurityException)
            {
                return false;
            }
        }
        foreach (var window in Snapshot())
        {
            if (window.IsDisposed || !PdfWorkspace.SamePath(window._filePath, fullPath)) continue;
            void Bring()
            {
                if (window.IsDisposed) return;
                if (window._owner is MainForm main && !main.IsDisposed) main.RestoreFromTray();
                if (!window.Visible) window.Show();
                if (window.WindowState == FormWindowState.Minimized) window.WindowState = FormWindowState.Normal;
                window.Activate();
            }
            if (window.InvokeRequired)
            {
                try { window.BeginInvoke(Bring); }
                catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or OperationCanceledException)
                {
                    // The window is already closing.
                }
            }
            else
            {
                Bring();
            }
            return true;
        }
        return false;
    }

    /// <summary>Closes the dimension windows attached to a main window after it has closed.</summary>
    internal static void CloseAllForOwner(Form owner) =>
        CloseWindows(window => ReferenceEquals(window._owner, owner));

    /// <summary>Closes any remaining dimension windows when the application exits.</summary>
    internal static void CloseAllForExit() => CloseWindows(_ => true);

    private static void CloseWindows(Func<DimensionWindow, bool> match)
    {
        foreach (var window in Snapshot())
        {
            if (window.IsDisposed || !match(window)) continue;
            void CloseNow()
            {
                if (window.IsDisposed) return;
                window._allowClose = true;
                window.Close();
            }
            if (window.InvokeRequired)
            {
                try { window.BeginInvoke(CloseNow); }
                catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or OperationCanceledException)
                {
                    // The window is already closing.
                }
            }
            else
            {
                CloseNow();
            }
        }
    }

    /// <summary>Asks about each dirty dimension window before the app window closes.</summary>
    internal static async Task<bool> ConfirmAllForExitAsync(Form? owner = null)
    {
        foreach (var window in Snapshot())
        {
            if (window.IsDisposed || !window._dirty) continue;
            if (owner != null && window._owner != null && !ReferenceEquals(window._owner, owner)) continue;
            var r = MessageBox.Show(owner ?? (IWin32Window)window,
                Loc.T("Save changes to the dimension file before closing?"), Loc.T("Close dimension file"),
                MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button1);
            if (r == DialogResult.Cancel) return false;
            if (r == DialogResult.No) window._dirty = false;
            if (r == DialogResult.Yes && !await window.SaveAsync()) return false;
        }
        return true;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        NativeTheme.TitleBar(Handle, ThemeManager.Active.IsDark);
    }

    private void OnThemeChanged()
    {
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(() => ApplyTheme(ThemeManager.Mode)); }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or OperationCanceledException)
            {
                // The window is already closing.
            }
            return;
        }
        ApplyTheme(ThemeManager.Mode);
    }

    private void ApplyTheme(AppThemeMode mode)
    {
        _theme = mode;
        if (IsDisposed) return;
        var theme = ModuleTheme.Ui(ModuleKind.Pdf);
        BackColor = theme.BgApp;
        _content.BackColor = theme.BgApp;
        _fallback.BackColor = theme.BgApp;
        _fallback.ForeColor = theme.FgMuted;
        _webView.DefaultBackgroundColor = theme.BgApp;
        _title.Invalidate();
        _ribbon.RefreshState();
        if (IsHandleCreated) NativeTheme.TitleBar(Handle, theme.IsDark);
        if (_webView.CoreWebView2 is not { } core) return;
        core.Profile.PreferredColorScheme = mode switch
        {
            AppThemeMode.Light => CoreWebView2PreferredColorScheme.Light,
            AppThemeMode.Dark => CoreWebView2PreferredColorScheme.Dark,
            _ => CoreWebView2PreferredColorScheme.Auto,
        };
    }

    private void ArrangeChrome()
    {
        if (IsDisposed) return;
        var s = ChromeStyle.Scale(this);
        var w = ClientSize.Width;
        var h = ClientSize.Height;
        if (w <= 0 || h <= 0) return;
        var titleH = (int)Math.Ceiling(40 * s);
        var ribbonH = (int)MathF.Ceiling(_ribbon.HeightCss * s);
        _title.SetBounds(0, 0, w, titleH);
        _ribbon.SetBounds(0, titleH, w, ribbonH);
        _content.SetBounds(0, titleH + ribbonH, w, Math.Max(10, h - titleH - ribbonH));
    }

    private void RefreshChrome()
    {
        if (IsDisposed) return;
        _shortcuts = LoadPdfShortcuts();
        _title.AccessibleName = Loc.T("Dimension editor tools");
        _ribbon.AccessibleName = Loc.T("Dimension editor tools");
        _title.SetTitle(_docTitle, _dirty);
        ApplyTheme(ThemeManager.Mode);
        _title.Invalidate();
        _ribbon.RefreshState();
        PostShortcuts();
    }

    private void PostShortcuts()
    {
        if (!_pageReady || IsDisposed) return;
        var payload = ModuleShortcuts.ToPayload(_shortcuts);
        PostRaw($"{{\"type\":\"shortcuts\",\"shortcuts\":{JsonSerializer.Serialize(payload)}}}");
    }

    private string ShortcutText(ModuleShortcutAction action) =>
        _shortcuts.TryGetValue(action, out var gesture) && gesture.IsValid ? gesture.Format() : "";

    private static string CloseLabel() => Loc.IsZh ? "关闭" : "Close";
    private static string OpenLabel() => Loc.IsZh ? "打开…" : "Open…";
    private static string SaveLabel() => Loc.IsZh ? "保存" : "Save";
    private static string SaveAsLabel() => Loc.IsZh ? "另存为…" : "Save as…";
    private static string UndoLabel() => Loc.IsZh ? "撤销" : "Undo";
    private static string RedoLabel() => Loc.IsZh ? "重做" : "Redo";

    private List<RibbonBarTab> BuildRibbonTabs()
    {
        bool Ready() => _pageReady && !_busy;

        var file = new RibbonBarPanel { Title = "File" };
        file.Items.Add(new RibbonBarItem
        {
            Id = "open", Icon = "folder-open", LabelOf = OpenLabel, Keys = "Ctrl+O",
            Click = () => OpenFromDialog(), Disabled = () => _busy || _closePrompting,
        });
        file.Items.Add(new RibbonBarItem
        {
            Id = "save", Icon = "save", LabelOf = SaveLabel,
            KeysOf = () => ShortcutText(ModuleShortcutAction.Save),
            Click = () => SendCommand("save"), Disabled = () => !Ready(),
        });
        file.Items.Add(new RibbonBarItem
        {
            Id = "save-as", Icon = "save-all", LabelOf = SaveAsLabel,
            KeysOf = () => ShortcutText(ModuleShortcutAction.SaveAs), Small = true,
            Click = () => SendCommand("save-as"), Disabled = () => !Ready(),
        });
        file.Items.Add(new RibbonBarItem
        {
            Id = "close", Icon = "x", LabelOf = CloseLabel, Small = true,
            Click = CloseWindow, Disabled = () => _busy,
        });

        var edit = new RibbonBarPanel { Title = "Edit" };
        edit.Items.Add(new RibbonBarItem
        {
            Id = "undo", Icon = "undo", LabelOf = UndoLabel,
            KeysOf = () => ShortcutText(ModuleShortcutAction.Undo),
            Click = () => SendCommand("undo"), Disabled = () => !Ready() || !_canUndo,
        });
        edit.Items.Add(new RibbonBarItem
        {
            Id = "redo", Icon = "redo", LabelOf = RedoLabel,
            KeysOf = () => ShortcutText(ModuleShortcutAction.Redo),
            Click = () => SendCommand("redo"), Disabled = () => !Ready() || !_canRedo,
        });
        edit.Items.Add(new RibbonBarItem
        {
            Id = "recalc-tolerance", Icon = "refresh",
            Label = "Recalculate tolerances",
            Desc = "Recalculate tolerances for all dimensions using drawing defaults and the API settings",
            Click = () => SendCommand("recalc-tolerance"),
            Disabled = () => !Ready() || _totalCount == 0,
        });
        edit.Items.Add(new RibbonBarItem
        {
            Id = "auto-number",
            IconOf = () => _autoNumber ? "check" : "list",
            Label = "Auto numbering",
            Desc = "Automatically renumber included dimensions by category in returned order when dimensions change; uncheck to keep numbers for manual editing",
            Click = () => SendCommand("toggle-auto-number"),
            Checked = () => _autoNumber,
            Disabled = () => !Ready(),
        });
        edit.Items.Add(new RibbonBarItem
        {
            Id = "start-number", Icon = "hash",
            LabelOf = () => Loc.IsZh ? $"起始编号 {_startNumber} · 递增 {_increment}" : $"Start {_startNumber} · Increment {_increment}",
            Desc = "First number and increment used by automatic numbering",
            Click = () => SendCommand("start-number"),
            Disabled = () => !Ready(),
        });
        edit.Items.Add(new RibbonBarItem
        {
            Id = "add-number", Icon = "plus",
            LabelOf = () => _addingNumber ? "Cancel adding" : "Add number",
            Desc = "Click a page to place a new number; click again to cancel",
            Click = () => SendCommand("add-number"),
            Checked = () => _addingNumber,
            Disabled = () => !Ready(),
        });
        edit.Items.Add(new RibbonBarItem
        {
            Id = "select-all", Icon = "select-all",
            LabelOf = () => _allSelected ? "Unselect all" : "Select all",
            Keys = "Ctrl+A",
            Click = () => SendCommand("select-all"),
            Checked = () => _allSelected,
            Disabled = () => !Ready() || _totalCount == 0,
        });

        var view = new RibbonBarPanel { Title = "View" };
        view.Items.Add(new RibbonBarItem
        {
            Id = "zoom-in", Icon = "zoom-in", Label = "Zoom in", Keys = "Ctrl+=",
            Click = () => SendCommand("zoom-in"), Disabled = () => !Ready() || !_canZoomIn,
        });
        view.Items.Add(new RibbonBarItem
        {
            Id = "zoom-out", Icon = "zoom-out", Label = "Zoom out", Keys = "Ctrl+-",
            Click = () => SendCommand("zoom-out"), Disabled = () => !Ready() || !_canZoomOut,
        });
        view.Items.Add(new RibbonBarItem
        {
            Id = "fit-width", Icon = "maximize", Label = "Fit width", Keys = "Ctrl+0",
            Click = () => SendCommand("fit-width"), Disabled = () => !Ready() || !_canFitWidth,
        });

        return new List<RibbonBarTab>
        {
            new() { Id = "home", Label = "Home", Panels = { file, edit, view } },
        };
    }

    private (string Label, Func<List<MenuItem>> Items)[] DimensionTitleMenus() => new (string, Func<List<MenuItem>>)[]
    {
        ("File", () => new List<MenuItem>
        {
            new()
            {
                Label = "Open…", Icon = MenuIcon.FromName("folder-open"), Shortcut = "Ctrl+O",
                Disabled = _busy || _closePrompting,
                Action = () => OpenFromDialog(),
            },
            CommandMenuItem("save", "Save", "save", ShortcutText(ModuleShortcutAction.Save)),
            CommandMenuItem("save-as", "Save as…", "save-all", ShortcutText(ModuleShortcutAction.SaveAs)),
            Sep(),
            new() { Label = CloseLabel(), Icon = MenuIcon.FromName("x"), Disabled = _busy, Action = CloseWindow },
        }),
        ("View", () => new List<MenuItem>
        {
            new()
            {
                Label = "Zoom in", Icon = MenuIcon.FromName("zoom-in"), Shortcut = "Ctrl+=",
                Disabled = !_pageReady || _busy || !_canZoomIn,
                Action = () => SendCommand("zoom-in"),
            },
            new()
            {
                Label = "Zoom out", Icon = MenuIcon.FromName("zoom-out"), Shortcut = "Ctrl+-",
                Disabled = !_pageReady || _busy || !_canZoomOut,
                Action = () => SendCommand("zoom-out"),
            },
            new()
            {
                Label = "Fit width", Icon = MenuIcon.FromName("maximize"), Shortcut = "Ctrl+0",
                Disabled = !_pageReady || _busy || !_canFitWidth,
                Action = () => SendCommand("fit-width"),
            },
        }),
        ("Tools", () => new List<MenuItem>
        {
            new()
            {
                Label = "Recalculate tolerances", Icon = MenuIcon.FromName("refresh"),
                Disabled = !_pageReady || _busy || _totalCount == 0,
                Action = () => SendCommand("recalc-tolerance"),
            },
            new()
            {
                Label = "Auto numbering",
                Icon = MenuIcon.FromName(_autoNumber ? "check" : "list"),
                Checked = _autoNumber,
                Disabled = !_pageReady || _busy,
                Action = () => SendCommand("toggle-auto-number"),
            },
            new()
            {
                Label = Loc.IsZh ? $"起始编号 {_startNumber} · 递增 {_increment}" : $"Start {_startNumber} · Increment {_increment}",
                Icon = MenuIcon.FromName("hash"),
                Disabled = !_pageReady || _busy,
                Action = () => SendCommand("start-number"),
            },
            Sep(),
            new() { Label = "Options...", Icon = MenuIcon.FromName("settings"), Action = ShowOptions },
        }),
        ("Help", () => new List<MenuItem>
        {
            new() { Label = "Check for updates...", Icon = MenuIcon.FromName("refresh"), Action = () => ShowUpdates() },
            new() { Label = "About BkCad", Icon = MenuIcon.FromName("info"), Action = ShowAbout },
        }),
    };

    private static MenuItem Sep() => new() { Separator = true };

    private MenuItem CommandMenuItem(string command, string label, string icon, string shortcut) => new()
    {
        Label = label,
        Icon = MenuIcon.FromName(icon),
        Shortcut = shortcut,
        Disabled = !_pageReady || _busy,
        Action = () => SendCommand(command),
    };

    private void SendCommand(string command)
    {
        if (!_pageReady || _busy) return;
        PostRaw($"{{\"type\":\"command\",\"command\":{JsonSerializer.Serialize(command)}}}");
    }

    private bool OpenFromDialog()
    {
        if (IsDisposed || _busy || _closePrompting) return false;
        var lastDir = _saveHost.LastDir;
        if (string.IsNullOrEmpty(lastDir) && !string.IsNullOrEmpty(_filePath))
            lastDir = Path.GetDirectoryName(_filePath) ?? "";
        using var dlg = new OpenFileDialog
        {
            Title = Loc.T("Open dimension file"),
            Filter = Loc.T(PdfWorkspace.SaveBk2dFilter),
            CheckFileExists = true,
            Multiselect = false,
            InitialDirectory = lastDir,
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return false;
        _saveHost.LastDir = Path.GetDirectoryName(dlg.FileName) ?? lastDir;
        return OpenFile(_owner is { IsDisposed: false } ? _owner : null, dlg.FileName);
    }

    private void CloseWindow()
    {
        if (_busy || IsDisposed) return;
        Close();
    }

    private void ShowOptions() => StandaloneSettings.Show(this, RefreshChrome);

    private void ShowUpdates() => _ = UpdateService.CheckNowAsync(this);

    private void ShowAbout()
    {
        using var dlg = new AboutAppDialog();
        dlg.ShowDialog(this);
    }

    private void ShowCommandPalette()
    {
        var action = CommandPaletteForm.ShowMenuCommands(this, FlattenDimensionMenus());
        action?.Invoke();
    }

    private List<(string Group, MenuItem Item)> FlattenDimensionMenus()
    {
        var list = new List<(string Group, MenuItem Item)>();
        foreach (var (label, items) in DimensionTitleMenus())
        {
            void Walk(IEnumerable<MenuItem> source, string group)
            {
                foreach (var it in source)
                {
                    if (it.Separator || it.Disabled || it.Action == null) continue;
                    if (it.Submenu != null)
                    {
                        Walk(it.Submenu, group);
                        continue;
                    }
                    list.Add((group, it));
                }
            }
            Walk(items(), label);
        }
        return list;
    }

    // ITitleHost -------------------------------------------------------------

    Form ITitleHost.HostForm => this;
    AppThemeMode ITitleHost.ThemePreference => ThemeManager.Mode;
    void ITitleHost.SetThemeMode(AppThemeMode mode)
    {
        AppStore.SaveTheme(mode);
        ThemeManager.Set(mode);
        RefreshChrome();
    }
    void ITitleHost.RunAppCommand(string name)
    {
        if (name == "CHECK_UPDATES") ShowUpdates();
        else if (name == "ABOUT") ShowAbout();
    }
    void ITitleHost.OpenSearch() => ShowCommandPalette();
    void ITitleHost.ShowHelp() => ShowCommandPalette();
    void ITitleHost.ShowOptions() => ShowOptions();
    void ITitleHost.Toast(string text) => ShowOwnerToast(text);
    bool ITitleHost.PdfMode => false;
    void ITitleHost.SetPdfMode(bool pdf) { }
    bool ITitleHost.PaintMode => false;
    void ITitleHost.SetPaintMode(bool paint) { }
    bool ITitleHost.MailMode => false;
    void ITitleHost.SetMailMode(bool mail) { }
    bool ITitleHost.ErpMode => false;
    void ITitleHost.SetErpMode(bool erp) { }
    bool ITitleHost.RemoteMode => false;
    void ITitleHost.SetRemoteMode(bool remote) { }
    void ITitleHost.OpenModuleInNewWindow(ModuleKind kind, Point? screenPoint) { }
    void ITitleHost.CloseOtherWindows() { }
    (string Label, Func<List<MenuItem>> Items)[] ITitleHost.TitleMenus() => DimensionTitleMenus();
    List<TitleQuick> ITitleHost.TitleQuick(float width)
    {
        var ready = _pageReady && !_busy;
        return new List<TitleQuick>
        {
            new("open", "folder-open", OpenLabel(), "Ctrl+O", !_busy && !_closePrompting,
                () => OpenFromDialog()),
            new("save", "save", SaveLabel(), ShortcutText(ModuleShortcutAction.Save), ready,
                () => SendCommand("save")),
            new("save-as", "save-all", SaveAsLabel(), ShortcutText(ModuleShortcutAction.SaveAs), ready,
                () => SendCommand("save-as")),
            new("close", "x", CloseLabel(), null, !_busy, CloseWindow),
            TitleQuick.Sep(),
            new("undo", "undo", UndoLabel(), ShortcutText(ModuleShortcutAction.Undo),
                ready && _canUndo, () => SendCommand("undo")),
            new("redo", "redo", RedoLabel(), ShortcutText(ModuleShortcutAction.Redo),
                ready && _canRedo, () => SendCommand("redo")),
        };
    }
    string ITitleHost.DocState => _dirty ? "Edited" : _saved ? "Saved" : "";
    int ITitleHost.WindowColorIndex => 0;
    bool ITitleHost.ShowWindowColor => false;

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (ModuleShortcuts.Matches(_shortcuts, ModuleShortcutAction.Undo, keyData))
        {
            SendCommand("undo");
            return true;
        }
        if (ModuleShortcuts.Matches(_shortcuts, ModuleShortcutAction.Redo, keyData))
        {
            SendCommand("redo");
            return true;
        }
        if (ModuleShortcuts.Matches(_shortcuts, ModuleShortcutAction.Save, keyData))
        {
            SendCommand("save");
            return true;
        }
        if (ModuleShortcuts.Matches(_shortcuts, ModuleShortcutAction.SaveAs, keyData))
        {
            SendCommand("save-as");
            return true;
        }
        var keys = keyData & Keys.KeyCode;
        var mods = keyData & (Keys.Control | Keys.Shift | Keys.Alt);
        if (_shortcuts.TryGetValue(ModuleShortcutAction.Redo, out var redoGesture) &&
            redoGesture == ModuleShortcuts.Default(ModuleKind.Pdf, ModuleShortcutAction.Redo) &&
            mods == (Keys.Control | Keys.Shift) && keys == Keys.Z)
        {
            SendCommand("redo");
            return true;
        }
        if (mods == Keys.Control)
        {
            if (keys == Keys.O)
            {
                OpenFromDialog();
                return true;
            }
            if (keys == Keys.K)
            {
                ShowCommandPalette();
                return true;
            }
            if (keys is Keys.Oemplus or Keys.Add)
            {
                SendCommand("zoom-in");
                return true;
            }
            if (keys is Keys.OemMinus or Keys.Subtract)
            {
                SendCommand("zoom-out");
                return true;
            }
            if (keys is Keys.D0 or Keys.NumPad0)
            {
                SendCommand("fit-width");
                return true;
            }
        }
        if (keyData == Keys.F1)
        {
            ShowCommandPalette();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private async Task StartAsync()
    {
        if (_started || IsDisposed) return;
        _started = true;
        var assets = Path.Combine(AppContext.BaseDirectory, "pdf-app");
        if (!File.Exists(Path.Combine(assets, "dimension.html")))
        {
            AppLog.Error("Dimension window unavailable: pdf-app/dimension.html is missing.");
            ShowFallback(Loc.T("The dimension window component is missing. Reinstall BkCad to restore it."));
            return;
        }
        try
        {
            var dataDir = Path.Combine(AppStore.Dir, "pdf-webview");
            Directory.CreateDirectory(dataDir);
            var env = await PdfWorkspace.SharedEnvironmentAsync(dataDir);
            if (IsDisposed) return;
            await _webView.EnsureCoreWebView2Async(env);
            if (IsDisposed) return;
            var core = _webView.CoreWebView2;
            if (core == null)
            {
                ShowFallback(Loc.T("The dimension window could not be loaded."));
                return;
            }
            var settings = core.Settings;
            settings.AreDefaultContextMenusEnabled = false;
            settings.AreDevToolsEnabled = false;
            settings.AreBrowserAcceleratorKeysEnabled = false;
            settings.IsStatusBarEnabled = false;
            settings.IsZoomControlEnabled = false;
            settings.IsBuiltInErrorPageEnabled = false;
            settings.IsPasswordAutosaveEnabled = false;
            settings.IsGeneralAutofillEnabled = false;
            settings.AreHostObjectsAllowed = false;
            core.SetVirtualHostNameToFolderMapping(PdfWorkspace.VirtualHost, assets,
                CoreWebView2HostResourceAccessKind.Allow);
            core.WebMessageReceived += OnWebMessageReceived;
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.DocumentTitleChanged += OnDocumentTitleChanged;
            core.NavigationCompleted += OnNavigationCompleted;
            ApplyTheme(_theme);
            core.Navigate(_url);
            _webView.Focus();
        }
        catch (WebView2RuntimeNotFoundException)
        {
            AppLog.Error("Dimension window unavailable: WebView2 runtime not found.");
            ShowFallback(Loc.T(
                "The Microsoft Edge WebView2 runtime is not installed. Install it from https://aka.ms/webview2 to use PDF files."));
        }
        catch (Exception ex)
        {
            AppLog.Error("Dimension window failed to start.", ex);
            ShowFallback(Loc.F("The dimension window could not start. {0}", ex.Message));
        }
    }

    private void ShowFallback(string message)
    {
        if (IsDisposed) return;
        var theme = ModuleTheme.Ui(ModuleKind.Pdf);
        _webView.Visible = false;
        _fallback.Text = message;
        _fallback.Font = ChromeStyle.Ui(13);
        _fallback.BackColor = theme.BgApp;
        _fallback.ForeColor = theme.FgMuted;
        _fallback.Visible = true;
        _fallback.BringToFront();
    }

    private void OnDocumentTitleChanged(object? sender, object e)
    {
        if (IsDisposed) return;
        var title = _webView.CoreWebView2?.DocumentTitle;
        if (string.IsNullOrWhiteSpace(title)) return;
        if (title.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            title.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return;
        Text = title.Length > 100 ? title[..100] : title;
    }

    private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (IsDisposed || e.IsSuccess) return;
        AppLog.Warn($"Dimension window navigation failed: {e.WebErrorStatus}");
        ShowFallback(Loc.T("The dimension window could not be loaded."));
    }

    // Bridge -----------------------------------------------------------------

    private void ReplyOk(string idRaw, object? result) =>
        PostRaw($"{{\"id\":{idRaw},\"ok\":true,\"result\":{JsonSerializer.Serialize(result)}}}");

    private void ReplyError(string idRaw, string error) =>
        PostRaw($"{{\"id\":{idRaw},\"ok\":false,\"error\":{JsonSerializer.Serialize(error)}}}");

    private void PostRaw(string json)
    {
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(() => PostRaw(json)); }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or OperationCanceledException)
            {
                // The window is closing; there is nobody left to answer.
            }
            return;
        }
        _webView.CoreWebView2?.PostWebMessageAsJson(json);
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (IsDisposed) return;
        JsonElement root;
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            root = doc.RootElement.Clone();
        }
        catch (JsonException ex)
        {
            AppLog.Warn("Dimension window: malformed message from the page was ignored.", ex);
            return;
        }
        if (root.ValueKind != JsonValueKind.Object) return;
        if (!root.TryGetProperty("type", out var typeEl) || typeEl.ValueKind != JsonValueKind.String) return;
        var type = typeEl.GetString();
        if (!root.TryGetProperty("id", out var idEl))
        {
            OnNotification(type, root);
            return;
        }
        _ = HandleRequestAsync(idEl.GetRawText(), type ?? "", root);
    }

    private void OnNotification(string? type, JsonElement message)
    {
        if (type == "window-close")
        {
            CloseFromPage();
        }
        else if (type == "window-toast")
        {
            var text = PdfWorkspace.ReadString(message, "message");
            if (text.Length > 0) ShowOwnerToast(text);
        }
        else if (type == "window-dirty")
        {
            _dirty = PdfWorkspace.ReadBool(message, "dirty");
        }
        else if (type == "window-state")
        {
            ApplyWindowState(message);
        }
        else if (type == "save-done")
        {
            var wait = _saveWait;
            _saveWait = null;
            wait?.TrySetResult(PdfWorkspace.ReadBool(message, "saved"));
        }
    }

    private void ApplyWindowState(JsonElement message)
    {
        if (IsDisposed) return;
        var wasReady = _pageReady;
        _pageReady = true;
        _dirty = PdfWorkspace.ReadBool(message, "dirty");
        _saved = PdfWorkspace.ReadBool(message, "saved");
        _busy = PdfWorkspace.ReadBool(message, "busy");
        _addingNumber = PdfWorkspace.ReadBool(message, "addingNumber");
        _autoNumber = PdfWorkspace.ReadBool(message, "autoNumber", true);
        _startNumber = (int)Math.Clamp(PdfWorkspace.ReadLong(message, "startNumber", 2), 1, 999);
        _increment = (int)Math.Clamp(PdfWorkspace.ReadLong(message, "increment", 1), 1, 10);
        _allSelected = PdfWorkspace.ReadBool(message, "allSelected");
        _totalCount = (int)Math.Clamp(PdfWorkspace.ReadLong(message, "total", 0), 0, int.MaxValue);
        _canZoomIn = PdfWorkspace.ReadBool(message, "canZoomIn");
        _canZoomOut = PdfWorkspace.ReadBool(message, "canZoomOut");
        _canFitWidth = PdfWorkspace.ReadBool(message, "canFitWidth");
        _canUndo = PdfWorkspace.ReadBool(message, "canUndo");
        _canRedo = PdfWorkspace.ReadBool(message, "canRedo");
        var title = PdfWorkspace.ReadString(message, "title");
        if (title.Length > 0) _docTitle = title;
        _title.SetTitle(_docTitle, _dirty);
        _title.Invalidate();
        _ribbon.RefreshState();
        Text = _dirty ? $"* {_docTitle}" : _docTitle;
        if (!wasReady) PostShortcuts();
    }

    private void CloseFromPage()
    {
        if (IsDisposed) return;
        void CloseNow()
        {
            _allowClose = true;
            if (!IsDisposed) Close();
        }
        if (InvokeRequired)
        {
            try { BeginInvoke(CloseNow); }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or OperationCanceledException)
            {
                // The window is already closing.
            }
            return;
        }
        CloseNow();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (_allowClose || e.CloseReason == CloseReason.FormOwnerClosing || !_dirty)
        {
            base.OnFormClosing(e);
            return;
        }
        if (_busy || _closePrompting)
        {
            e.Cancel = true;
            return;
        }
        var r = MessageBox.Show(this, Loc.T("Save changes to the dimension file before closing?"),
            Loc.T("Close dimension file"), MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button1);
        if (r == DialogResult.Cancel)
        {
            e.Cancel = true;
            return;
        }
        if (r == DialogResult.No)
        {
            _dirty = false;
            base.OnFormClosing(e);
            return;
        }
        e.Cancel = true;
        _closePrompting = true;
        _ = ConfirmSaveThenCloseAsync();
    }

    private async Task ConfirmSaveThenCloseAsync()
    {
        bool saved;
        try
        {
            saved = await SaveAsync();
        }
        catch (Exception ex)
        {
            AppLog.Error("Dimension window save before close failed.", ex);
            saved = false;
        }
        finally
        {
            _closePrompting = false;
        }
        if (!saved || IsDisposed) return;
        _allowClose = true;
        if (IsHandleCreated) BeginInvoke(new Action(() => { if (!IsDisposed) Close(); }));
    }

    private async Task<bool> SaveAsync()
    {
        if (!_dirty) return true;
        if (IsDisposed || _webView.CoreWebView2 == null) return false;
        var wait = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _saveWait?.TrySetResult(false);
        _saveWait = wait;
        PostRaw("{\"type\":\"save\"}");
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        using var cancel = timeout.Token.Register(() => wait.TrySetResult(false));
        return await wait.Task;
    }

    private void ShowOwnerToast(string text)
    {
        if (_owner is not MainForm main || main.IsDisposed) return;
        void Show()
        {
            if (!main.IsDisposed) main.Toast(text);
        }
        if (main.InvokeRequired)
        {
            try { main.BeginInvoke(Show); }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or OperationCanceledException)
            {
                // The owner is closing.
            }
            return;
        }
        Show();
    }

    private bool IsToken(string token) =>
        !string.IsNullOrEmpty(_token) && string.Equals(token, _token, StringComparison.Ordinal);

    private async Task HandleRequestAsync(string idRaw, string type, JsonElement p)
    {
        try
        {
            switch (type)
            {
                case "open-dimension-file":
                {
                    await Task.Yield();
                    ReplyOk(idRaw, OpenFromDialog());
                    break;
                }
                case "dimension-file-info":
                {
                    if (_filePath is not { Length: > 0 })
                        throw new InvalidOperationException(Loc.T("The dimension file could not be read."));
                    var info = new FileInfo(_filePath);
                    if (!info.Exists)
                        throw new FileNotFoundException(Loc.T("The dimension file could not be read."), _filePath);
                    ReplyOk(idRaw, new Dictionary<string, object>
                    {
                        ["path"] = _filePath,
                        ["name"] = Path.GetFileName(_filePath),
                        ["size"] = info.Length,
                        ["user"] = PdfWorkspace.ResolveDimensionLogUser(RoamService.Shared.Username, Environment.UserName),
                    });
                    break;
                }
                case "read-chunk":
                {
                    var requested = PdfWorkspace.ReadString(p, "path");
                    if (_filePath is not { Length: > 0 } ||
                        !PdfWorkspace.TryGetLocalFilePath(requested, out var local) ||
                        !PdfWorkspace.SamePath(local, _filePath))
                        throw new UnauthorizedAccessException(Loc.T("Access to the file was denied."));
                    var offset = PdfWorkspace.ReadLong(p, "offset");
                    if (offset < 0)
                        throw new InvalidOperationException(Loc.T("The dimension file could not be read."));
                    var length = (int)Math.Clamp(PdfWorkspace.ReadLong(p, "length", 512 * 1024), 1, 4 * 1024 * 1024);
                    ReplyOk(idRaw, await ReadFileChunkAsync(local, offset, length));
                    break;
                }
                case "transfer-import-info":
                {
                    var token = PdfWorkspace.ReadString(p, "token");
                    if (!IsToken(token) || !PdfTransfers.TryGet(token, out var transfer) || transfer == null)
                        throw new InvalidOperationException(Loc.T("The PDF transfer is no longer active."));
                    ReplyOk(idRaw, new Dictionary<string, object?>
                    {
                        ["meta"] = JsonNode.Parse(transfer.MetaJson),
                        ["lengths"] = transfer.Lengths,
                    });
                    break;
                }
                case "transfer-import-chunk":
                {
                    var token = PdfWorkspace.ReadString(p, "token");
                    if (!IsToken(token) || !PdfTransfers.TryGet(token, out var transfer) || transfer == null)
                        throw new InvalidOperationException(Loc.T("The PDF transfer is no longer active."));
                    var offset = PdfWorkspace.ReadLong(p, "offset");
                    var length = (int)Math.Clamp(PdfWorkspace.ReadLong(p, "length", 512 * 1024), 1, 4 * 1024 * 1024);
                    ReplyOk(idRaw, transfer.ReadChunk(offset, length));
                    break;
                }
                case "transfer-import-result":
                {
                    var token = PdfWorkspace.ReadString(p, "token");
                    var ok = PdfWorkspace.ReadBool(p, "ok");
                    var error = PdfWorkspace.ReadString(p, "error");
                    if (IsToken(token))
                    {
                        PdfTransfers.Release(token);
                        if (!ok) AppLog.Warn($"Dimension window import failed: {error}");
                    }
                    ReplyOk(idRaw, null);
                    break;
                }
                case "dimension-recalc-tolerances":
                {
                    DimensionToleranceRecalcRequest? request;
                    try
                    {
                        request = p.Deserialize<DimensionToleranceRecalcRequest>(BridgeJson);
                    }
                    catch (JsonException)
                    {
                        throw new InvalidOperationException(Loc.T("The tolerance recalculation request is invalid."));
                    }
                    if (request?.Dimensions is not { Count: > 0 } dimensions)
                        throw new InvalidOperationException(Loc.T("The tolerance recalculation request is invalid."));
                    var result = await ErpTranslateClient.Shared.RecalculateDimensionTolerancesAsync(
                        dimensions, request.DrawingDefaultTolerance, CancellationToken.None);
                    AppLog.Info($"Dimension tolerance recalculation: {dimensions.Count} dimensions -> {result.Tolerances.Count} results, default {result.DefaultTolerance?.Kind ?? "none"} ({result.DefaultTolerance?.Source ?? "none"}).");
                    ReplyOk(idRaw, JsonSerializer.SerializeToNode(result, BridgeJson));
                    break;
                }
                case "save-begin":
                {
                    await Task.Yield();
                    ReplyOk(idRaw, _saveHost.Begin(PdfWorkspace.ReadString(p, "name"),
                        PdfWorkspace.ReadString(p, "path"), PdfWorkspace.ReadString(p, "source"),
                        PdfWorkspace.ReadBool(p, "ask", true), PdfWorkspace.ReadBool(p, "track", true)));
                    break;
                }
                case "save-chunk":
                    await _saveHost.WriteChunkAsync(PdfWorkspace.ReadString(p, "token"), PdfWorkspace.ReadString(p, "data"));
                    ReplyOk(idRaw, true);
                    break;
                case "save-end":
                {
                    var result = _saveHost.End(PdfWorkspace.ReadString(p, "token")) as Dictionary<string, object>;
                    if (result != null && result.TryGetValue("path", out var savedPath) && savedPath is string path &&
                        PdfWorkspace.TryGetLocalFilePath(path, out var fullPath))
                        _filePath = fullPath;
                    ReplyOk(idRaw, result);
                    break;
                }
                case "save-abort":
                    _saveHost.Abort(PdfWorkspace.ReadString(p, "token"));
                    ReplyOk(idRaw, null);
                    break;
                default:
                    ReplyError(idRaw, Loc.T("Unknown request."));
                    break;
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Dimension window request {type} failed: {ex.GetType().Name}: {ex.Message}");
            ReplyError(idRaw, PdfWorkspace.DescribeError(ex));
        }
    }

    private static async Task<string> ReadFileChunkAsync(string path, long offset, int length)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException(Loc.T("The dimension file could not be read."), path);
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (offset > 0) fs.Seek(offset, SeekOrigin.Begin);
        var buffer = new byte[length];
        var total = 0;
        while (total < length)
        {
            var n = await fs.ReadAsync(buffer.AsMemory(total, length - total));
            if (n == 0) break;
            total += n;
        }
        return total == 0 ? "" : Convert.ToBase64String(buffer, 0, total);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            lock (Gate) Windows.Remove(this);
            _saveWait?.TrySetResult(false);
            _saveWait = null;
            ThemeManager.Changed -= OnThemeChanged;
            if (_token != null) PdfTransfers.Release(_token);
            _saveHost.Dispose();
            _webView.Dispose();
        }
        base.Dispose(disposing);
    }
}
