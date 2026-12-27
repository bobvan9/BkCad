// The application shell: a WPF window around the editor (the WinForms-shaped
// controls live in Ui/), assembled like the reference app.js/shell.js chrome
// (titlebar, ribbon, doc tabs, floating command line, view nav, status bar,
// dock) with the Skia canvas in between.
//
// Canvas coordinates: the camera works in CSS pixels (like the reference's
// viewport), the Skia surface is device pixels, and chrome is painted through
// ChromeStyle's DPI scale.

using System.Drawing.Imaging;
using System.Drawing.Printing;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using BkCad.App.Chrome;
using BkCad.App.Erp;
using BkCad.App.Mail;
using BkCad.App.Paint;
using BkCad.App.Panels;
using BkCad.App.Pdf;
using BkCad.App.Remote;
using BkCad.App.Roam;
using BkCad.App.ThreeD;
using BkCad.App.Translate;
using BkCad.Core;
using BkCad.Editor;
using BkCad.Editor.Commands;
using BkCad.Editor.Panels;
using BkCad.Geometry;
using BkCad.Imaging;
using BkCad.Io;
using BkCad.Io.Export;
using BkCad.Rendering;
using SkiaSharp;
using CadEditor = BkCad.Editor.Editor;
using MenuItem = BkCad.App.Chrome.MenuItem;
using ThreeDSettings = BkCad.ThreeD.App.Settings;

namespace BkCad.App;

public sealed partial class MainForm : Form, IPropertiesHost, IRibbonHost, ITitleHost, IDocBarHost,
    ICommandLineHost, IStatusHost, IViewNavHost, IDockHost
{
    private sealed class Doc
    {
        public required string Id;
        public required EditorDoc Ed;
        public IDisposable Watch = null!;
        public (double Cx, double Cy, double Scale)? View;
        public bool FitPending;
        /// <summary>The plot window picked for this drawing (not saved with the drawing).</summary>
        public double[]? PlotWindow;
        /// <summary>The recovery copy exists (the session asks for one for every open drawing).</summary>
        public bool Recorded;
        /// <summary>The modified flag the latest recovery copy was written with.</summary>
        public bool? RecModified;
        public Task? AutosaveRun;
        public Task? AutosaveNext;
        public string Name => Ed.Name;
        public Drawing Drawing => Ed.Drawing;
    }

    private readonly Camera _cam = new();
    private readonly Painter _painter;
    private readonly OverlayPainter _overlay = new();
    private readonly CanvasRenderer _renderer;
    private readonly ShellUi _ui;
    private readonly ShellApp _app;
    private readonly CadEditor _editor;

    private readonly List<Doc> _docs = new();
    private Doc? _doc;
    private int _idleDocMinutes = AppStore.LoadIdleTabMinutes(ModuleKind.TwoD);
    private readonly IdleTabCloser<Doc> _idleDocs;
    private readonly List<(double Cx, double Cy, double Scale)> _viewStack = new();
    private readonly List<Action> _afterSize = new();
    private bool _sized;
    private IReadOnlyList<string>? _pendingMissingFonts;

    private readonly TitleBarControl _title;
    private readonly RibbonControl _ribbon;
    private readonly DocBarControl _docBar;
    private readonly StatusBarControl _status;
    private readonly ViewNavControl _nav;
    private readonly Panel _workspace;
    private readonly CadCanvas _canvas;
    private readonly DockHost _dock;
    private readonly CommandLine _cmdLine;
    private BkCad.App.Chrome.ThemeMode _themePref = BkCad.App.Chrome.ThemeMode.System;
    private bool _clean;
    private bool _panning;
    private bool _cmdlineDown;
    private bool _threeDMode;
    private ThreeDWorkspace? _threeD;
    private bool _pdfMode;
    private PdfWindows _pdfs = null!;
    private PdfWorkspace _pdf => _pdfs.Active;
    private string _pdfTitle = "Untitled.pdf";
    private bool _pdfDirty;
    private bool _paintMode;
    private PaintWorkspace _paint = null!;
    private string _paintTitle = "Untitled.png";
    private bool _paintDirty;
    private bool _mailMode;
    private MailWorkspace _mail = null!;
    private string _mailTitle = "Mail";
    private bool _erpMode;
    private ErpWorkspace _erp = null!;
    private bool _remoteMode;
    private RemoteWorkspace _remote = null!;
    private Dictionary<ModuleKind, Dictionary<ModuleShortcutAction, HotkeyGesture>> _shortcuts = null!;
    private bool _closeConfirmed;
    private readonly StartupChoice? _startup;
    private ModuleKind? _detachedWorkspace;

    private readonly PropertiesModel _propsModel;
    private readonly LayerModel _layerModel;
    private readonly BlockModel _blockModel;
    private readonly PropertiesPaletteControl _propsPalette;
    private readonly LayerManagerControl _layerManager;
    private readonly BlockLibraryControl _blockLib;

    private readonly System.Windows.Forms.Timer _refreshTimer = new() { Interval = 30 };
    private readonly System.Windows.Forms.Timer _viewTimer = new() { Interval = 150 };
    private readonly System.Windows.Forms.Timer _toastTimer = new() { Interval = 400 };
    private readonly System.Windows.Forms.Timer _sessionTimer = new() { Interval = 300 };
    private readonly List<(string Text, DateTime Until, bool Error)> _toasts = new();
    private readonly List<(RectangleF Rect, Action Run)> _startRects = new();

    // Autosave and session (the reference's IndexedDB recovery storage).
    private const int AutosaveMs = 1500;
    private readonly RecoveryStore _recovery = new(AppStore.Dir);
    private readonly Dictionary<string, System.Windows.Forms.Timer> _autosaveTimers = new();
    private readonly HashSet<Task> _autosaving = new();
    private SessionState _session = null!;
    private bool _ownsSession = true;
    private bool _recoveryFailed;
    private int _docSeq;
    private readonly List<Doc> _discarded = new();

    private TextBox? _textEditor;
    private TaskCompletionSource<string?>? _textTcs;
    private bool _finishingText;

    private System.Windows.Media.Imaging.WriteableBitmap? _bitmap;
    private SKSurface? _surface;

    public MainForm(Drawing drawing, string name) : this(drawing, name, null) { }

    internal MainForm(StartupChoice startup) : this(new Drawing(), "Drawing1", startup) { }

    internal MainForm(bool detached, ModuleKind? workspace = null) : this(new Drawing(), "Drawing1", null, detached, workspace) { }

    private MainForm(Drawing drawing, string name, StartupChoice? startup, bool detached = false, ModuleKind? workspace = null)
    {
        _startup = startup;
        _detachedWorkspace = workspace;
        Loc.Set(AppStore.LoadLanguage());
        _themePref = AppStore.LoadTheme();
        ThemeManager.Set(_themePref);
        ThreeDTheme.SyncChoice(_themePref);

        Text = "BkCad";
        Icon = AppIcon.Small;
        MinimumSize = new Size(900, 600);
        StartPosition = FormStartPosition.CenterScreen;
        ApplyInitialWindowSize(!detached);
        KeyPreview = true;
        AutoScaleMode = AutoScaleMode.Dpi;

        _cam.SetSize(800, 600);
        _painter = new Painter(_cam);
        _renderer = new CanvasRenderer(this);
        _ui = new ShellUi(this);
        _app = new ShellApp(this);
        _editor = new CadEditor(_renderer, _cam, _overlay, _ui, CommandRegistry.BuildRegistry(),
            AppStore.LoadSettings())
        {
            App = _app,
        };

        _propsModel = new PropertiesModel(this);
        _layerModel = new LayerModel(() => _doc?.Drawing);
        _blockModel = new BlockModel(() => _doc?.Drawing);
        _propsPalette = new PropertiesPaletteControl(_propsModel, RunRegisteredCommand);
        _layerManager = new LayerManagerControl(_layerModel);
        _blockLib = new BlockLibraryControl(_blockModel,
            () => _ = _editor.RunAsync("BLOCK"),
            name => _ = _editor.RunAsync("INSERT", new CmdMisc.InsertArgs { Name = name }));

        _title = new TitleBarControl(this);
        _ribbon = new RibbonControl(this);
        _docBar = new DocBarControl(this);
        _status = new StatusBarControl(this);
        _workspace = new Panel { BackColor = ModuleTheme.Ui(ModuleKind.TwoD).BgApp };
        _canvas = new CadCanvas(this);
        _nav = new ViewNavControl(this);
        _dock = new DockHost(this)
        {
            Visible = false,
            Width = (int)(320 * ChromeStyle.Scale(this)),
        };
        _cmdLine = new CommandLine(this);

        _workspace.Controls.Add(_canvas);
        _workspace.Controls.Add(_nav);
        _workspace.Controls.Add(_dock);
        Controls.Add(_workspace);
        Controls.Add(_status);
        Controls.Add(_docBar);
        Controls.Add(_ribbon);
        Controls.Add(_title);
        _pdfs = new PdfWindows { Visible = false };
        _pdfs.Changed += OnPdfWindowsChanged;
        Controls.Add(_pdfs);
        _paint = new PaintWorkspace { Visible = false };
        _paint.TitleChanged += SetPaintTitle;
        _paint.ViewingChanged += () =>
        {
            if (_paintMode) _title.Invalidate();
        };
        Controls.Add(_paint);
        _mail = new MailWorkspace { Visible = false };
        _mail.TitleChanged += SetMailTitle;
        _mailTitle = _mail.Title;
        Controls.Add(_mail);
        _erp = new ErpWorkspace { Visible = false };
        Controls.Add(_erp);
        _remote = new RemoteWorkspace { Visible = false };
        _remote.StateChanged += () =>
        {
            if (_remoteMode) _title.Invalidate();
        };
        Controls.Add(_remote);
        ApplyModuleShortcuts(AppStore.LoadModuleShortcuts());

        _refreshTimer.Tick += (_, _) =>
        {
            _refreshTimer.Stop();
            RefreshAll();
        };
        _viewTimer.Tick += (_, _) =>
        {
            _viewTimer.Stop();
            RefreshPanels(force: false);
        };
        _toastTimer.Tick += (_, _) =>
        {
            var now = DateTime.UtcNow;
            _toasts.RemoveAll(t => t.Until <= now);
            if (_toasts.Count == 0) _toastTimer.Stop();
            _canvas.Invalidate();
        };
        _sessionTimer.Tick += (_, _) =>
        {
            _sessionTimer.Stop();
            WriteSession();
            // Make sure every open drawing has a recovery copy.
            foreach (var d in _docs)
            {
                if (d.Recorded) continue;
                d.Recorded = true;
                Autosave(d);
            }
        };

        ThemeManager.Changed += ApplyTheme;
        AppModules.Changed += OnModulesChanged;
        Resize += (_, _) => ArrangeChrome();
        DpiChanged += (_, _) =>
        {
            if (_dock.Width < (int)(320 * ChromeStyle.Scale(this)))
                _dock.Width = (int)(320 * ChromeStyle.Scale(this));
            ArrangeChrome();
        };
        Load += (_, _) =>
        {
            ArrangeChrome();
            ApplyTheme();
            _sized = true;
            SyncCanvasCameraSize();
            foreach (var fn in _afterSize.ToArray()) fn();
            _afterSize.Clear();
            _canvas.Focus();
            _cmdLine.Log("Ready. Type a command, or pick a tool from the ribbon. Press F1 for help.", "muted");
            ApplyStartup();
        };
        Shown += (_, _) =>
        {
            if (_pendingMissingFonts is { } fonts)
            {
                _pendingMissingFonts = null;
                BeginInvoke(() =>
                {
                    if (!IsDisposed) MissingFontsDialog.Show(this, fonts);
                });
            }
            BeginInvoke(() =>
            {
                if (!IsDisposed) _mail.ResolveRoamedStorage();
            });
            _ = UpdateService.OnStartupAsync(this);
        };

        EnableFileDrop(this);

        _idleDocs = new IdleTabCloser<Doc>(
            () => _idleDocMinutes,
            doc => ReferenceEquals(doc, _doc),
            doc => !doc.Drawing.Modified,
            doc => _ = CloseDocAsync(doc));

        // Every window of the process shares one recovery session.
        JoinSession();
        if (!detached)
        {
            if (startup == null)
            {
                if (!(_ownsSession && RestoreSession())) AddDoc(drawing, name, null);
            }
            else
            {
                AddDoc(drawing, name, null);
            }
        }
        ApplySettings();
        RestoreDock();
        if (!detached && !_ownsSession)
            ShowToast("The app is also open in another window. Drawings in this window are not kept for recovery, so save your work.", error: false);
    }

    /// <summary>
    /// Starts windowed at the configured percentage of the screen's width and
    /// height, clamped to the minimum window size, or maximized when requested
    /// or when the screen itself cannot fit the minimum size.
    /// </summary>
    internal static (Size Size, bool Maximized) InitialWindowFor(Rectangle screen, Size minimum, StartupWindowSettings? settings = null)
    {
        var s = (settings ?? StartupWindowSettings.Default).Normalized();
        if (s.Mode == StartupWindowMode.Maximized) return (Size.Empty, true);
        if (screen.Width < minimum.Width || screen.Height < minimum.Height) return (Size.Empty, true);
        var w = (int)Math.Round(screen.Width * s.WidthPercent / 100.0);
        var h = (int)Math.Round(screen.Height * s.HeightPercent / 100.0);
        return (new Size(Math.Max(minimum.Width, w), Math.Max(minimum.Height, h)), false);
    }

    private void ApplyInitialWindowSize(bool applyStartupChoice)
    {
        var settings = applyStartupChoice ? AppStore.LoadStartupWindow() : StartupWindowSettings.Default;
        var (size, maximized) = InitialWindowFor(Screen.PrimaryScreen.Bounds, MinimumSize, settings);
        if (maximized) WindowState = FormWindowState.Maximized;
        else Size = size;
    }

    internal void ApplyStartupWindowNow(StartupWindowSettings settings)
    {
        if (IsDisposed) return;
        settings = settings.Normalized();
        if (settings.Mode == StartupWindowMode.MinimizedToTray)
        {
            HideToTray();
            return;
        }
        var (size, maximized) = InitialWindowFor(Screen.PrimaryScreen.Bounds, MinimumSize, settings);
        if (maximized)
        {
            if (WindowState != FormWindowState.Maximized) WindowState = FormWindowState.Maximized;
            return;
        }
        if (WindowState != FormWindowState.Normal) WindowState = FormWindowState.Normal;
        var work = Screen.FromControl(this).WorkingArea;
        var x = Math.Clamp(Left + (Width - size.Width) / 2,
            work.Left, Math.Max(work.Left, work.Right - size.Width));
        var y = Math.Clamp(Top + (Height - size.Height) / 2,
            work.Top, Math.Max(work.Top, work.Bottom - size.Height));
        Bounds = new Rectangle(x, y, size.Width, size.Height);
    }

    private void SyncCanvasCameraSize()
    {
        var w = _canvas.ClientSize.Width;
        var h = _canvas.ClientSize.Height;
        if (w <= 0 || h <= 0) return;
        var s = ChromeStyle.Scale(_canvas);
        _cam.SetSize(w / s, h / s);
    }

    private void ApplyStartup()
    {
        if (_startup != null) ApplyChoice(_startup);
        if (_detachedWorkspace is { } workspace)
        {
            _detachedWorkspace = null;
            EnterWorkspace(workspace);
        }
    }

    /// <summary>
    /// Brings this window forward on a file it already shows; false when the
    /// window does not hold that file.
    /// </summary>
    internal bool ActivateIfOpen(string path)
    {
        var kind = Program.ClassifyPath(path);
        if (kind == StartupKind.OpenPaint)
        {
            if (!_paint.ActivatePath(path)) return false;
            SetPaintMode(true);
            return true;
        }
        if (kind == StartupKind.OpenPdf)
        {
            if (!_pdfs.ActivatePath(path)) return false;
            SetPdfMode(true);
            return true;
        }
        if (kind == StartupKind.OpenDimension)
        {
            if (!DimensionWindow.ActivatePath(path)) return false;
            SetPdfMode(true);
            return true;
        }
        if (kind == StartupKind.Open3D)
        {
            if (_threeD == null || !_threeD.ActivatePath(path)) return false;
            SetThreeDMode(true);
            return true;
        }
        if (kind != StartupKind.Open2D) return false;
        var doc = _docs.FirstOrDefault(d => SamePath(d.Ed.File, path));
        if (doc == null) return false;
        LeaveOtherModes();
        Activate(doc);
        return true;
    }

    private void LeaveOtherModes()
    {
        if (_pdfMode) SetPdfMode(false);
        if (_paintMode) SetPaintMode(false);
        if (_threeDMode) SetThreeDMode(false);
        if (_mailMode) SetMailMode(false);
        if (_erpMode) SetErpMode(false);
        if (_remoteMode) SetRemoteMode(false);
    }

    internal ModuleKind ActiveModule =>
        _pdfMode ? ModuleKind.Pdf
        : _paintMode ? ModuleKind.Pic
        : _mailMode ? ModuleKind.Mail
        : _erpMode ? ModuleKind.Erp
        : _remoteMode ? ModuleKind.Remote
        : _threeDMode ? ModuleKind.ThreeD
        : ModuleKind.TwoD;

    internal void EnterWorkspace(ModuleKind kind)
    {
        switch (kind)
        {
            case ModuleKind.TwoD: LeaveOtherModes(); break;
            case ModuleKind.Pdf: SetPdfMode(true); break;
            case ModuleKind.Pic: SetPaintMode(true); break;
            case ModuleKind.ThreeD: SetThreeDMode(true); break;
            case ModuleKind.Mail: SetMailMode(true); break;
            case ModuleKind.Erp: SetErpMode(true); break;
            case ModuleKind.Remote: SetRemoteMode(true); break;
        }
    }

    private static bool SamePath(string? a, string? b)
    {
        if (a == null || b == null) return false;
        try
        {
            return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
        {
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }
    }

    private void OnModulesChanged()
    {
        if (IsDisposed) return;
        if (_pdfMode && !AppModules.IsEnabled(AppModule.Pdf)) SetPdfMode(false);
        if (_paintMode && !AppModules.IsEnabled(AppModule.Pic)) SetPaintMode(false);
        if (!AppModules.IsEnabled(AppModule.ThreeD)) ReleaseThreeD();
        if (_mailMode && !AppModules.IsEnabled(AppModule.Mail)) SetMailMode(false);
        if (_erpMode && !AppModules.IsEnabled(AppModule.Erp)) SetErpMode(false);
        if (_remoteMode && (!AppModules.IsEnabled(AppModule.Remote) || !RemoteComponent.IsInstalled)) SetRemoteMode(false);
        _title.Invalidate();
    }

    /// <summary>
    /// Opens a file handed in from outside the app (a desktop double-click, a
    /// second launch or a drop) in this window's workspace: drawings join the
    /// drawing tabs and PDFs, pictures and 3D files join their workspace's window
    /// tabs instead of opening another main window.
    /// </summary>
    internal bool OpenFromShell(StartupChoice startup)
    {
        if (startup.Path is not { Length: > 0 } path) return false;
        switch (startup.Kind)
        {
            case StartupKind.Open2D:
                LeaveOtherModes();
                OpenPath(path);
                return true;
            case StartupKind.OpenPdf:
                if (!RequireModule(AppModule.Pdf)) return false;
                SetPdfMode(true);
                _pdfs.OpenPath(path);
                return true;
            case StartupKind.OpenDimension:
                if (!RequireModule(AppModule.Pdf)) return false;
                SetPdfMode(true);
                return DimensionWindow.OpenFile(this, path);
            case StartupKind.OpenPaint:
                if (!RequireModule(AppModule.Pic)) return false;
                SetPaintMode(true);
                _paint.OpenPath(path);
                return true;
            case StartupKind.Open3D:
                if (!RequireModule(AppModule.ThreeD)) return false;
                SetThreeDMode(true);
                _ = EnsureThreeD().OpenFileAsync(path);
                return true;
            default:
                return false;
        }
    }

    /// <summary>Opens a captured screenshot as an unsaved picture ready for editing in the PIC workspace.</summary>
    internal bool OpenScreenshotImage(SKBitmap image)
    {
        if (!RequireModule(AppModule.Pic)) return false;
        SetPaintMode(true);
        _paint.OpenCapturedImage(image);
        _paint.Activate();
        return true;
    }

    private bool RequireModule(AppModule module)
    {
        if (AppModules.IsEnabled(module)) return true;
        ShowToast(Loc.F("The {0} module is turned off in Options > General.", Loc.T(AppModules.Label(module))), error: true);
        return false;
    }

    private void ApplyChoice(StartupChoice startup)
    {
        if (startup.Kind == StartupKind.Open2D && startup.Path is { Length: > 0 } drawingPath)
        {
            LeaveOtherModes();
            OpenPath(drawingPath);
        }
        else if (startup.Kind == StartupKind.Open3D && startup.Path is { Length: > 0 } modelPath)
        {
            if (!RequireModule(AppModule.ThreeD)) return;
            SetThreeDMode(true);
            _ = EnsureThreeD().OpenFileAsync(modelPath);
        }
        else if (startup.Kind == StartupKind.NewPdf)
        {
            if (!RequireModule(AppModule.Pdf)) return;
            SetPdfMode(true);
        }
        else if (startup.Kind == StartupKind.OpenPdf && startup.Path is { Length: > 0 } pdfPath)
        {
            if (!RequireModule(AppModule.Pdf)) return;
            SetPdfMode(true);
            _pdfs.OpenPath(pdfPath);
        }
        else if (startup.Kind == StartupKind.OpenDimension && startup.Path is { Length: > 0 } dimensionPath)
        {
            if (!RequireModule(AppModule.Pdf)) return;
            SetPdfMode(true);
            DimensionWindow.OpenFile(this, dimensionPath);
        }
        else if (startup.Kind == StartupKind.NewPaint)
        {
            if (!RequireModule(AppModule.Pic)) return;
            SetPaintMode(true);
        }
        else if (startup.Kind == StartupKind.OpenPaint && startup.Path is { Length: > 0 } picturePath)
        {
            if (!RequireModule(AppModule.Pic)) return;
            SetPaintMode(true);
            _paint.OpenPath(picturePath);
        }
        else if (startup.Kind == StartupKind.Mail)
        {
            if (!RequireModule(AppModule.Mail)) return;
            SetMailMode(true);
        }
        else if (startup.Kind == StartupKind.Erp)
        {
            if (!RequireModule(AppModule.Erp)) return;
            SetErpMode(true);
        }
        else if (startup.Kind == StartupKind.Remote)
        {
            SetRemoteMode(true);
        }
    }

    // Session (process-wide) ------------------------------------------------
    // Every window of the process belongs to one recovery session: one lock
    // file, the records kept from the previous run, and session.json listing
    // the drawings of all windows. The records of the previous run stay
    // listed when the chooser starts fresh.

    private sealed class SessionState
    {
        public required RecoveryStore Store;
        public bool Initialized;
        public FileStream? Lock;
        public bool Owned = true;
        public bool Unread;
        public List<string>? Kept;
        public MainForm? LastActive;
        public readonly List<MainForm> Windows = new();
    }

    private static readonly Dictionary<string, SessionState> Sessions = new(StringComparer.OrdinalIgnoreCase);

    private void JoinSession()
    {
        var dir = AppStore.Dir;
        SessionState s;
        lock (Sessions)
        {
            if (!Sessions.TryGetValue(dir, out s!))
            {
                s = new SessionState { Store = new RecoveryStore(dir) };
                Sessions[dir] = s;
            }
        }
        lock (s)
        {
            if (!s.Initialized)
            {
                s.Initialized = true;
                s.Owned = AcquireSessionLock(s, dir);
                if (s.Owned)
                {
                    try
                    {
                        var (readable, session) = s.Store.GetSession();
                        if (!readable) s.Unread = true;
                        else if (session is { Docs.Count: > 0 }) s.Kept = [.. session.Docs];
                    }
                    catch (Exception ex)
                    {
                        AppLog.Warn("Recovery session could not be read.", ex);
                        s.Unread = true;
                    }
                }
            }
            _ownsSession = s.Owned;
            s.Windows.Add(this);
            s.LastActive ??= this;
        }
        _session = s;
    }

    private void LeaveSession()
    {
        if (_session is null) return;
        var s = _session;
        lock (s)
        {
            s.Windows.Remove(this);
            if (ReferenceEquals(s.LastActive, this)) s.LastActive = s.Windows.LastOrDefault();
            if (s.Windows.Count > 0) return;
            // The last window of this profile closed: the next one starts afresh.
            s.Lock?.Dispose();
            s.Lock = null;
            s.Initialized = false;
            s.Owned = true;
            s.Unread = false;
            s.Kept = null;
            s.LastActive = null;
        }
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        _session.LastActive = this;
    }

    // The reference's beforeunload: ask about each unsaved document (3D has nothing to
    // save and never prompts), then write pending recovery copies now. The copies are
    // written synchronously here, so nothing can still be pending after.
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // Closing the last window puts it away to the tray icon instead of exiting, so the
        // icon stays; with another window still open, or from the tray's Exit (CloseForExit),
        // the window really closes.
        if (!_closeConfirmed && AppWindows.Current is { WindowCount: <= 1 })
        {
            e.Cancel = true;
            HideToTray();
            return;
        }
        if (!_closeConfirmed)
        {
            e.Cancel = true;
            if (_closePrompting) return;
            _closePrompting = true;
            _ = ConfirmThenCloseAsync();
            return;
        }
        base.OnFormClosing(e);
        if (e.Cancel)
        {
            _closeConfirmed = false;
            return;
        }
        CommitClose();
        _sessionTimer.Stop();
    }

    /// <summary>Asks about each unsaved document; false keeps the window open.</summary>
    internal async Task<bool> ConfirmCloseAsync()
    {
        _discarded.Clear();
        if (HasUnsavedWork &&
            (!Visible || WindowState == FormWindowState.Minimized))
            RestoreFromTray();
        if (!await _pdfs.ConfirmAllForCloseAsync()) return false;
        if (!_paint.ConfirmAllForClose()) return false;
        if (!await DimensionWindow.ConfirmAllForExitAsync(this)) return false;
        foreach (var doc in _docs.ToArray())
        {
            if (!doc.Drawing.Modified) continue;
            var r = MessageBox.Show(this, Loc.F("Save changes to {0}?", doc.Name), Loc.T("Close BkCad"),
                MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (r == DialogResult.Cancel) return false;
            if (r == DialogResult.Yes)
            {
                if (!SaveDrawing(doc, saveAs: false)) return false;
            }
            else
            {
                _discarded.Add(doc);
                if (_autosaveTimers.Remove(doc.Id, out var timer))
                {
                    timer.Stop();
                    timer.Dispose();
                }
            }
        }
        FlushAutosave();
        return true;
    }

    internal bool HasUnsavedWork =>
        _pdfs.AnyDirty || _paint.AnyDirty || _docs.Any(d => d.Drawing.Modified) || DimensionWindow.AnyDirty;

    private bool _closePrompting;

    // Closing asks asynchronously about unsaved documents; the window stays open
    // (cancelled close) until the user has answered, then closes for real.
    private async Task ConfirmThenCloseAsync()
    {
        bool confirmed;
        try
        {
            confirmed = await ConfirmCloseAsync();
        }
        catch (Exception ex)
        {
            AppLog.Error("Close confirmation failed.", ex);
            confirmed = false;
        }
        finally
        {
            _closePrompting = false;
        }
        if (!confirmed || IsDisposed) return;
        _closeConfirmed = true;
        // Window.Close() ignores a re-entrant call made from inside its own Closing handler,
        // so finish the close once the cancelled Close() call has returned.
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!IsDisposed) Close();
        }));
    }

    /// <summary>Finishes a confirmed close: drawings the user chose not to save lose their recovery copies.</summary>
    private void CommitClose()
    {
        foreach (var doc in _discarded)
        {
            if (!doc.Drawing.Modified || !_docs.Contains(doc)) continue;
            _recovery.Delete(doc.Id);
        }
        _discarded.Clear();
    }

    /// <summary>Closes the window as part of exiting the app; ConfirmCloseAsync already asked.</summary>
    internal void CloseForExit()
    {
        if (IsDisposed) return;
        _closeConfirmed = true;
        Close();
    }

    // Notification area -----------------------------------------------------
    // Closing the last window puts it away to the tray icon; minimizing any
    // window stays on the taskbar, and only the tray's Exit ends the app.

    private void HideToTray()
    {
        Hide();
        AppWindows.Current?.ShowTrayHintOnce();
    }

    internal void RestoreFromTray()
    {
        if (IsDisposed) return;
        if (!Visible) Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        BringToFront();
        var hwnd = Hwnd;
        if (hwnd != IntPtr.Zero) SetForegroundWindow(hwnd);
    }

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    // Documents --------------------------------------------------------------

    private Doc AddDoc(Drawing drawing, string name, string? file, string? id = null)
    {
        var doc = new Doc
        {
            Id = id ?? $"d{Base36(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())}{Base36(++_docSeq)}",
            Ed = new EditorDoc
            {
                Drawing = drawing,
                Index = new SpatialIndex(drawing),
                Name = name,
                File = file,
            },
        };
        doc.Watch = drawing.On(change => OnChange(doc, change));
        _docs.Add(doc);
        _idleDocs.Track(doc);
        Activate(doc, fresh: true);
        SaveSession();
        return doc;
    }

    private static string Base36(long v)
    {
        const string digits = "0123456789abcdefghijklmnopqrstuvwxyz";
        if (v <= 0) return "0";
        var sb = new StringBuilder();
        while (v > 0)
        {
            sb.Insert(0, digits[(int)(v % 36)]);
            v /= 36;
        }
        return sb.ToString();
    }

    private string NextName()
    {
        var i = 1;
        var names = new HashSet<string>(_docs.Select(d => d.Name));
        while (names.Contains($"Drawing{i}")) i++;
        return $"Drawing{i}";
    }

    private void Activate(Doc doc, bool fresh = false)
    {
        if (ReferenceEquals(_doc, doc) && !fresh) return;
        if (_doc != null)
        {
            _doc.View = (_cam.Cx, _cam.Cy, _cam.Scale);
            _idleDocs.Touch(_doc);
        }
        if (_editor.Busy) _editor.CancelAll();
        _doc = doc;
        _idleDocs.Touch(doc);
        if (doc.View is { } v && !doc.FitPending) _cam.SetState(v.Cx, v.Cy, v.Scale);
        else ZoomExtentsSoon(doc);
        _editor.Attach(doc.Ed);
        RefreshAll();
        _canvas.Invalidate();
        SaveSession();
    }

    private void ZoomExtentsSoon(Doc doc)
    {
        doc.FitPending = true;
        WhenSized(() =>
        {
            if (!doc.FitPending || !ReferenceEquals(_doc, doc)) return;
            doc.FitPending = false;
            _editor.ZoomExtents();
            doc.View = (_cam.Cx, _cam.Cy, _cam.Scale);
        });
    }

    private void WhenSized(Action fn)
    {
        if (_sized) fn();
        else _afterSize.Add(fn);
    }

    private void OnChange(Doc doc, ChangeInfo change)
    {
        ScheduleAutosave(doc);
        doc.Ed.Index.ApplyChange(change);
        if (!ReferenceEquals(_doc, doc)) return;
        var alive = _editor.Selection
            .Where(id => doc.Drawing.Get(id) is { } e && doc.Drawing.LayerEditable(e.Layer))
            .ToList();
        if (alive.Count != _editor.Selection.Count) _editor.SetSelection(alive);
        _editor.RefreshGrips();
        _editor.DrawOverlay();
        ScheduleRefresh();
    }

    private void ScheduleRefresh()
    {
        _refreshTimer.Stop();
        _refreshTimer.Start();
    }

    // Autosave and session ---------------------------------------------------

    /// <summary>
    /// Claim the recovery session, like the reference's navigator.locks lock:
    /// held until the last window of the process closes. The lock file is
    /// deleted then, so a crashed run never leaves a stale claim.
    /// </summary>
    private static bool AcquireSessionLock(SessionState s, string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Session lock folder could not be created; assuming a single window.", ex);
            return true;
        }
        try
        {
            s.Lock = new FileStream(Path.Combine(dir, "session.lock"),
                FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (Exception ex)
        {
            AppLog.Warn("Session lock could not be created; assuming a single window.", ex);
            return true;
        }
    }

    private void ScheduleAutosave(Doc doc)
    {
        if (_autosaveTimers.Remove(doc.Id, out var old))
        {
            old.Stop();
            old.Dispose();
        }
        var timer = new System.Windows.Forms.Timer { Interval = AutosaveMs };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            timer.Dispose();
            _autosaveTimers.Remove(doc.Id);
            Autosave(doc);
        };
        _autosaveTimers[doc.Id] = timer;
        timer.Start();
    }

    /// <summary>
    /// Write a recovery copy. Copies of one drawing are written one at a time:
    /// two at once could finish in either order and leave the older one stored.
    /// Asked again meanwhile, one more copy follows the one being written.
    /// </summary>
    private Task Autosave(Doc doc)
    {
        if (doc.AutosaveNext != null) return doc.AutosaveNext;
        Task p;
        if (doc.AutosaveRun != null) p = doc.AutosaveNext = RunAutosaveAfter(doc.AutosaveRun, doc);
        else p = RunAutosave(doc);
        doc.AutosaveRun = p;
        _autosaving.Add(p);
        _ = FinishAutosave(doc, p);
        return p;
    }

    private async Task RunAutosaveAfter(Task run, Doc doc)
    {
        try
        {
            await run;
        }
        catch (Exception ex)
        {
            // The failure was already reported by RunAutosave; keep the detail for diagnosis.
            AppLog.Warn("Autosave follow-up run failed.", ex);
        }
        doc.AutosaveNext = null;
        await RunAutosave(doc);
    }

    private Task RunAutosave(Doc doc)
    {
        if (!_ownsSession || !_docs.Contains(doc)) return Task.CompletedTask;
        // Read the flag with the data: edits made while encoding belong to the next copy.
        var modified = doc.Drawing.Modified;
        try
        {
            var data = NativeFile.Encode(doc.Drawing);
            var rec = new RecoveryRecord
            {
                Id = doc.Id,
                Name = doc.Name,
                File = doc.Ed.File,
                Data = data,
                View = doc.View is { } v ? [v.Cx, v.Cy, v.Scale] : null,
                Modified = modified,
                SavedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            };
            if (!_recovery.Put(rec)) throw new IOException("Recovery storage is not available");
            _recoveryFailed = false;
            doc.RecModified = modified;
            // Saved again without a change while encoding (a command that changed nothing).
            if (modified && !doc.Drawing.Modified && !_autosaveTimers.ContainsKey(doc.Id)) ScheduleAutosave(doc);
        }
        catch (Exception ex)
        {
            if (!_recoveryFailed)
                ShowToast("Drawings cannot be kept for recovery (storage is unavailable or full). Save your work to a file.", error: true);
            _recoveryFailed = true;
            AppLog.Error("Recovery autosave failed.", ex);
        }
        return Task.CompletedTask;
    }

    private async Task FinishAutosave(Doc doc, Task p)
    {
        try
        {
            await p;
        }
        catch (Exception ex)
        {
            AppLog.Warn("Autosave task failed.", ex);
        }
        _autosaving.Remove(p);
        if (ReferenceEquals(doc.AutosaveRun, p)) doc.AutosaveRun = null;
    }

    /// <summary>Write pending recovery copies now; every copy in progress is written.</summary>
    private void FlushAutosave()
    {
        foreach (var (id, timer) in _autosaveTimers)
        {
            timer.Stop();
            timer.Dispose();
            var doc = _docs.FirstOrDefault(d => d.Id == id);
            if (doc != null) Autosave(doc);
        }
        _autosaveTimers.Clear();
    }

    private void SaveSession()
    {
        if (!_ownsSession) return;
        _sessionTimer.Stop();
        _sessionTimer.Start();
    }

    private void WriteSession()
    {
        if (!_ownsSession) return;
        var s = _session;
        lock (s)
        {
            if (s.Unread)
            {
                // The drawings of last time were not restored because they could not
                // be read. Keep them listed, or the next start would delete their copies.
                var (readable, last) = s.Store.GetSession();
                if (!readable) return;
                s.Unread = false;
                s.Kept = last?.Docs ?? new List<string>();
            }
            // session.json lists the drawings of every window of the process.
            var docs = new List<string>();
            foreach (var w in s.Windows)
                foreach (var d in w._docs)
                    if (!docs.Contains(d.Id)) docs.Add(d.Id);
            var kept = (s.Kept ?? new List<string>()).Where(id => !docs.Contains(id));
            var active = s.LastActive?._doc?.Id ?? _doc?.Id;
            s.Store.SetSession(new RecoverySession { Docs = [.. kept, .. docs], Active = active });
        }
    }

    private bool RestoreSession()
    {
        var (readable, session) = _recovery.GetSession();
        List<RecoveryRecord>? all = !readable
            ? null
            : session is { Docs.Count: > 0 } ? _recovery.All() : new List<RecoveryRecord>();
        if (all == null)
        {
            _session.Unread = true;
            return false;
        }
        if (session == null || session.Docs.Count == 0) return false;
        var byId = new Dictionary<string, RecoveryRecord>();
        foreach (var r in all) byId.TryAdd(r.Id, r);
        Doc? active = null;
        var damaged = new List<string>();
        foreach (var id in session.Docs)
        {
            if (!byId.TryGetValue(id, out var r)) continue;
            try
            {
                var drawing = NativeFile.Decode(r.Data);
                if (r.Modified) drawing.MarkSaved(-1);
                var doc = AddDoc(drawing, r.Name, r.File, r.Id);
                if (r.View is { Length: 3 } view)
                {
                    // The saved view wins over the zoom extents queued when it was added.
                    doc.View = (view[0], view[1], view[2]);
                    doc.FitPending = false;
                    _cam.SetState(view[0], view[1], view[2]);
                }
                if (id == session.Active) active = doc;
            }
            catch (Exception ex)
            {
                AppLog.Error($"Recovery copy for {(r.File != null ? NativeFile.BaseName(r.File) : r.Name)} could not be restored.", ex);
                damaged.Add(r.File != null ? NativeFile.BaseName(r.File) : r.Name);
            }
        }
        if (damaged.Count > 0)
        {
            AppLog.Warn($"Recovery copies damaged: {string.Join(", ", damaged)}");
            var what = damaged.Count == 1 ? $"\"{damaged[0]}\"" : Loc.F("{0} drawings", damaged.Count);
            ShowToast(Loc.F("{0} could not be recovered because the copy kept on this computer is damaged.", what), error: true);
        }
        // Clean up recovery records that no longer belong to the session.
        foreach (var r in all)
            if (!session.Docs.Contains(r.Id)) _recovery.Delete(r.Id);
        if (active != null) Activate(active);
        else if (_docs.Count > 0) Activate(_docs[^1]);
        if (_docs.Count > 0) AppLog.Info($"Restored {_docs.Count} drawing(s) from the last session.");
        return _docs.Count > 0;
    }

    private void RefreshAll()
    {
        UpdateTitle();
        _title.Invalidate();
        RefreshDocTabs();
        _ribbon.RefreshState();
        _status.RefreshState();
        RefreshPanels(force: false);
    }

    private void RefreshDocTabs() => _docBar.Invalidate();

    internal void UpdateTitle()
    {
        if (_pdfMode)
        {
            _title.SetTitle(_pdfTitle, _pdfDirty);
            Text = (_pdfDirty ? "* " : "") + _pdfTitle + " - PDF";
            return;
        }
        if (_paintMode)
        {
            _title.SetTitle(_paintTitle, _paintDirty);
            Text = (_paintDirty ? "* " : "") + _paintTitle + " - PIC";
            return;
        }
        if (_mailMode)
        {
            _title.SetTitle(_mailTitle, false);
            Text = _mailTitle + " - MAIL";
            return;
        }
        if (_erpMode)
        {
            _title.SetTitle("ERP", false);
            Text = "ERP - BkCad";
            return;
        }
        if (_remoteMode)
        {
            _title.SetTitle("REMOTE", false);
            Text = "REMOTE - BkCad";
            return;
        }
        if (_threeDMode)
        {
            _threeD?.SyncChrome();
            return;
        }
        var name = _doc?.Name ?? "";
        var modified = _doc?.Drawing.Modified ?? false;
        _title.SetTitle(name.Length > 0 ? name : "BkCad", modified);
        Text = _doc != null ? (modified ? "* " : "") + _doc.Name + " - BkCad" : "BkCad";
    }

    private void OnPdfWindowsChanged()
    {
        _pdfTitle = _pdf.Title;
        _pdfDirty = _pdf.Dirty;
        if (!_pdfMode) return;
        UpdateTitle();
        _title.Invalidate();
    }
    internal void SetThreeDTitle(string name, bool modified)
    {
        _title.SetTitle(name, modified);
        Text = (modified ? "* " : "") + name + " - 3D";
        _title.RefreshThreeD();
    }

    internal void RefreshTitleChrome() => _title.Invalidate();

    private void SetPaintTitle(string name, bool modified)
    {
        _paintTitle = name;
        _paintDirty = modified;
        if (!_paintMode) return;
        UpdateTitle();
        _title.Invalidate();
    }

    private void SetMailTitle(string title)
    {
        _mailTitle = title;
        if (!_mailMode) return;
        UpdateTitle();
        _title.Invalidate();
    }

    public bool ThreeDMode => _threeDMode;
    ThreeDWorkspace ITitleHost.ThreeD => EnsureThreeD();
    public bool PdfMode => _pdfMode;
    public bool PaintMode => _paintMode;
    public bool MailMode => _mailMode;
    public bool ErpMode => _erpMode;
    public bool RemoteMode => _remoteMode;
    public int WindowColorIndex { get; internal set; }
    bool ITitleHost.ShowWindowColor => AppWindows.Current is { WindowCount: > 1 };
    int ITitleHost.WindowColorIndex => WindowColorIndex;

    // The 3D workspace owns a render thread and a GPU device, so a window
    // builds it only when it first shows 3D.
    private ThreeDWorkspace EnsureThreeD()
    {
        if (_threeD == null)
        {
            _threeD = new ThreeDWorkspace(this) { Visible = false };
            Controls.Add(_threeD);
        }
        return _threeD;
    }

    /// <summary>Drops the 3D workspace and its renderer, GPU buffers and open documents when the module is turned off.</summary>
    private void ReleaseThreeD()
    {
        if (_threeDMode) SetThreeDMode(false);
        if (_threeD is not { } workspace) return;
        _threeD = null;
        Controls.Remove(workspace);
        try
        {
            workspace.Dispose();
        }
        catch (Exception ex)
        {
            AppLog.Warn("3D workspace could not be released.", ex);
        }
        if (IsDisposed) return;
        UpdateTitle();
        _title.Invalidate();
    }

    internal ThreeDWorkspace ThreeDWorkspace => EnsureThreeD();
    internal PdfWindows PdfWindows => _pdfs;
    internal PaintWorkspace PaintWorkspace => _paint;

    /// <summary>Closes a detached target immediately, without asking to save what it holds.</summary>
    internal void CloseDetachedSilently()
    {
        if (IsDisposed) return;
        _closeConfirmed = true;
        _closePrompting = false;
        Close();
    }

    public void SetThreeDMode(bool threeD)
    {
        if (threeD && !RequireModule(AppModule.ThreeD)) return;
        if (threeD)
        {
            _pdfMode = false;
            _paintMode = false;
            _mailMode = false;
            _erpMode = false;
            _remoteMode = false;
        }
        if (_threeDMode == threeD) return;
        _threeDMode = threeD;
        ArrangeChrome();
        if (threeD)
        {
            var workspace = EnsureThreeD();
            workspace.Activate();
            workspace.FocusViewport();
            AppLog.Info("Workspace: 3D");
        }
        else
        {
            UpdateTitle();
            _canvas.Focus();
            _title.Invalidate();
        }
        _title.RefreshThreeD();
    }

    public void SetPdfMode(bool pdf)
    {
        if (pdf && !RequireModule(AppModule.Pdf)) return;
        if (_pdfMode == pdf) return;
        _pdfMode = pdf;
        if (pdf)
        {
            _threeDMode = false;
            _paintMode = false;
            _mailMode = false;
            _erpMode = false;
            _remoteMode = false;
        }
        ArrangeChrome();
        if (pdf)
        {
            _pdfs.Activate();
            UpdateTitle();
            AppLog.Info("Workspace: PDF");
        }
        else
        {
            UpdateTitle();
            _canvas.Focus();
            _title.Invalidate();
        }
        _title.RefreshThreeD();
    }

    public void SetPaintMode(bool paint)
    {
        if (paint && !RequireModule(AppModule.Pic)) return;
        if (_paintMode == paint) return;
        _paintMode = paint;
        if (paint)
        {
            _pdfMode = false;
            _threeDMode = false;
            _mailMode = false;
            _erpMode = false;
            _remoteMode = false;
        }
        ArrangeChrome();
        if (paint)
        {
            _paint.Activate();
            UpdateTitle();
            AppLog.Info("Workspace: PIC");
        }
        else
        {
            UpdateTitle();
            _canvas.Focus();
            _title.Invalidate();
        }
        _title.RefreshThreeD();
    }

    public void SetMailMode(bool mail)
    {
        if (mail && !RequireModule(AppModule.Mail)) return;
        if (_mailMode == mail) return;
        _mailMode = mail;
        if (mail)
        {
            _pdfMode = false;
            _threeDMode = false;
            _paintMode = false;
            _erpMode = false;
            _remoteMode = false;
        }
        ArrangeChrome();
        if (mail)
        {
            _mail.Activate();
            UpdateTitle();
            AppLog.Info("Workspace: MAIL");
        }
        else
        {
            UpdateTitle();
            _canvas.Focus();
            _title.Invalidate();
        }
        _title.RefreshThreeD();
    }

    public void SetErpMode(bool erp)
    {
        if (erp && !RequireModule(AppModule.Erp)) return;
        if (_erpMode == erp) return;
        _erpMode = erp;
        if (erp)
        {
            _pdfMode = false;
            _threeDMode = false;
            _paintMode = false;
            _mailMode = false;
            _remoteMode = false;
        }
        ArrangeChrome();
        if (erp)
        {
            _erp.Activate();
            UpdateTitle();
            AppLog.Info("Workspace: ERP");
        }
        else
        {
            UpdateTitle();
            _canvas.Focus();
            _title.Invalidate();
        }
        _title.RefreshThreeD();
    }

    public void SetRemoteMode(bool remote)
    {
        if (remote && !RequireModule(AppModule.Remote)) return;
        if (remote && !RemoteComponent.IsInstalled)
        {
            ShowToast(Loc.T("The remote component is not installed."), error: true);
            return;
        }
        if (_remoteMode == remote) return;
        _remoteMode = remote;
        if (remote)
        {
            _pdfMode = false;
            _threeDMode = false;
            _paintMode = false;
            _mailMode = false;
            _erpMode = false;
        }
        ArrangeChrome();
        if (remote)
        {
            _remote.Activate();
            UpdateTitle();
            AppLog.Info("Workspace: REMOTE");
        }
        else
        {
            UpdateTitle();
            _canvas.Focus();
            _title.Invalidate();
        }
        _title.RefreshThreeD();
    }

    internal void RefreshRemoteWorkspace()
    {
        if (_remoteMode) _remote.Reload();
    }

    internal void OnErpSessionChanged()
    {
        if (IsDisposed) return;
        _remote.OnErpSessionChanged();
        _title.Invalidate();
        _canvas.Invalidate();
    }

    private async Task<bool> CloseDocAsync(Doc doc)
    {
        if (!_docs.Contains(doc)) return true;
        if (doc.Drawing.Modified)
        {
            var r = MessageBox.Show(this, Loc.F("Save changes to {0}?", doc.Name), Loc.T("Close drawing"),
                MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (r == DialogResult.Cancel) return false;
            if (r == DialogResult.Yes && !SaveDrawing(doc, saveAs: false)) return false;
        }
        var i = _docs.IndexOf(doc);
        if (i < 0) return true;
        doc.Watch.Dispose();
        _docs.RemoveAt(i);
        _idleDocs.Forget(doc);
        if (_autosaveTimers.Remove(doc.Id, out var timer))
        {
            timer.Stop();
            timer.Dispose();
        }
        _recovery.Delete(doc.Id);
        if (ReferenceEquals(_doc, doc))
        {
            _doc = null;
            var next = _docs.Count > 0 ? _docs[Math.Min(i, _docs.Count - 1)] : null;
            if (next != null) Activate(next);
            else ShowStart();
        }
        RefreshDocTabs();
        SaveSession();
        AppLog.Info(doc.Ed.File is { Length: > 0 } file ? $"Closed drawing: {file}" : $"Closed drawing: {doc.Name}");
        return true;
    }

    /// <summary>Closes every document tab of this window (2D, PDF, PIC and 3D); false when the user cancels.</summary>
    internal async Task<bool> CloseAllTabsAsync()
    {
        if (IsDisposed) return true;
        if (HasUnsavedWork && (!Visible || WindowState == FormWindowState.Minimized)) RestoreFromTray();
        if (!await CloseAllDocsAsync()) return false;
        if (!await _pdfs.CloseAllAsync()) return false;
        if (!_paint.CloseAllWindows()) return false;
        _threeD?.CloseAllWindows();
        if (!IsDisposed) UpdateTitle();
        return true;
    }

    private void ShowStart()
    {
        _editor.Detach();
        _renderer.SetSelection(new HashSet<int>());
        _renderer.SetPreview(null);
        _renderer.SetHidden(null);
        _renderer.SetHover(null);
        _doc = null;
        // Palettes have nothing to show without a drawing.
        foreach (var id in _dock.OpenIds.ToList()) _dock.Close(id);
        RefreshAll();
        _canvas.Invalidate();
    }

    private void NewDrawing()
    {
        var doc = AddDoc(new Drawing(), NextName(), null);
        WhenSized(() =>
        {
            doc.FitPending = false;
            if (!ReferenceEquals(_doc, doc)) return;
            // An empty A4-landscape-sized area in millimetres.
            _cam.Fit(-10, -10, 290, 200);
            _editor.ViewChanged();
            doc.View = (_cam.Cx, _cam.Cy, _cam.Scale);
        });
    }

    private void OpenSample()
    {
        var doc = AddDoc(Sample.SampleDrawing(), "Sample plate", null);
        ZoomExtentsSoon(doc);
        _cmdLine.Log("Opened the sample drawing.", "muted");
    }

    // Files ------------------------------------------------------------------

    internal void OpenDrawing(Drawing drawing, string name, string? file = null) =>
        AddDoc(drawing, name, file);

    private void OpenFile(string title = "Open drawing",
        string filter = "Drawings (*.dwg;*.dxf;*.cad)|*.dwg;*.dxf;*.cad|DXF (*.dxf)|*.dxf|DWG (*.dwg)|*.dwg|BkCad drawing (*.cad)|*.cad|All files (*.*)|*.*")
    {
        using var dlg = new OpenFileDialog { Title = Loc.T(title), Filter = Loc.T(filter) };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        OpenPath(dlg.FileName);
    }

    /// <summary>
    /// Open a file on disk as a drawing (the reference _openBuffer): only
    /// drawings are taken, a file that is already open comes forward, and an
    /// untouched empty drawing is replaced.
    /// </summary>
    private void OpenPath(string path)
    {
        if (ImageFile.IsSupported(path))
        {
            if (!RequireModule(AppModule.Pic)) return;
            SetPaintMode(true);
            _paint.OpenPath(path);
            return;
        }
        var name = Path.GetFileName(path);
        var kind = NativeFile.FileKind(path);
        if (kind == null)
        {
            ShowToast("Choose a .dwg or .dxf file.", error: true);
            return;
        }
        var existing = _docs.FirstOrDefault(d =>
            d.Ed.File != null && string.Equals(d.Ed.File, path, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            Activate(existing);
            return;
        }
        try
        {
            var report = new ImportReport();
            var drawing = kind == "native"
                ? NativeFile.Decode(File.ReadAllBytes(path))
                : Dxf.ImportFile(path, report);
            var doc = AddDoc(drawing, NativeFile.BaseName(path), path);
            var blank = _docs.FirstOrDefault(d =>
                !ReferenceEquals(d, doc) && d.Ed.File == null &&
                d.Drawing.Entities.Count == 0 && !d.Drawing.Modified && !d.Drawing.CanUndo);
            if (blank != null) _ = CloseDocAsync(blank);
            ZoomExtentsSoon(doc);
            AppLog.Info($"Opened drawing: {path} ({drawing.Entities.Count} objects)");
            _cmdLine.Log(Loc.F("Opened {0} ({1:N0} objects)", name, drawing.Entities.Count), "muted");
            if (report.SkippedEntityCount > 0)
            {
                AppLog.Warn($"Skipped unsupported objects in {path}: {report.SkippedSummary}");
                _cmdLine.Log(Loc.F("Skipped unsupported objects: {0}", report.SkippedSummary), "muted");
            }
            if (report.MissingFonts.Count > 0)
            {
                _cmdLine.Log(Loc.F("Missing fonts: {0}", string.Join(", ", report.MissingFonts)), "muted");
                ShowMissingFontsNotice(report.MissingFonts.ToArray());
            }
        }
        catch (Exception ex)
        {
            AppLog.Error($"Could not open drawing: {path}", ex);
            const string unsupportedVersion = "File version not supported: ";
            var message = ex is NotSupportedException &&
                          ex.Message.StartsWith(unsupportedVersion, StringComparison.Ordinal)
                ? Loc.F("Unsupported DWG version ({0}). Save the file as DXF or as a DWG from R14 (AC1014) or newer, then open it again.",
                    ex.Message[unsupportedVersion.Length..])
                : ex.Message;
            _cmdLine.Log(Loc.F("Could not open the file. {0}", message), "error");
        }
    }

    private void ShowMissingFontsNotice(IReadOnlyList<string> fonts)
    {
        if (IsDisposed) return;
        if (!IsHandleCreated || !Visible)
        {
            _pendingMissingFonts = fonts;
            return;
        }
        BeginInvoke(() =>
        {
            if (!IsDisposed) MissingFontsDialog.Show(this, fonts);
        });
    }

    // Files dragged in from Explorer open in this window's workspace tabs, like
    // files handed to the app from outside. Every control takes the drop, so
    // the cursor anywhere over the window offers copy; dialogs are windows of
    // their own and take no drops, so a drop cannot land behind one that is open.
    private void EnableFileDrop(System.Windows.UIElement root)
    {
        if (root.AllowDrop) return;
        root.AllowDrop = true;
        root.PreviewDragEnter += DragFilesOver;
        root.PreviewDragOver += DragFilesOver;
        root.PreviewDrop += DropFilesOnto;
    }

    private static bool HasDroppedFiles(System.Windows.DragEventArgs e) =>
        e.Data?.GetDataPresent(System.Windows.DataFormats.FileDrop) == true;

    private static void DragFilesOver(object sender, System.Windows.DragEventArgs e)
    {
        if (!HasDroppedFiles(e)) return;
        e.Effects = System.Windows.DragDropEffects.Copy;
        e.Handled = true;
    }

    private void DropFilesOnto(object sender, System.Windows.DragEventArgs e)
    {
        if (e.Data?.GetData(System.Windows.DataFormats.FileDrop) is not string[] files) return;
        e.Handled = true;
        foreach (var path in files)
        {
            if (AppWindows.Current is { } windows && windows.OpenFileFromShell(path)) continue;
            OpenPath(path);
        }
    }

    private bool SaveDrawing(Doc doc, bool saveAs)
    {
        var path = doc.Ed.File;
        if (saveAs || path == null || NativeFile.FileKind(path) is not ("dxf" or "dwg"))
        {
            using var dlg = new SaveFileDialog
            {
                Title = Loc.T("Save drawing"),
                Filter = Loc.T("DWG (*.dwg)|*.dwg|DXF (*.dxf)|*.dxf|BkCad drawing (*.cad)|*.cad"),
                FileName = doc.Name,
            };
            if (dlg.ShowDialog(this) != DialogResult.OK) return false;
            path = dlg.FileName;
        }
        try
        {
            if (NativeFile.FileKind(path) == "native") File.WriteAllBytes(path, NativeFile.Encode(doc.Drawing));
            else Dxf.ExportFile(doc.Drawing, path);
            doc.Ed.File = path;
            doc.Ed.Name = NativeFile.BaseName(path);
            doc.Drawing.MarkSaved();
            UpdateTitle();
            RefreshDocTabs();
            Autosave(doc);
            AppLog.Info($"Saved drawing: {path}");
            _cmdLine.Log(Loc.F("Saved {0}", Path.GetFileName(path)), "muted");
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error($"Could not save drawing: {path}", ex);
            _cmdLine.Log(Loc.F("Could not save the file. {0}", ex.Message), "error");
            return false;
        }
    }

    private void ExportAs(string kind)
    {
        var doc = _doc;
        if (doc == null) return;
        using var dlg = new SaveFileDialog
        {
            Title = Loc.T(kind == "dxf" ? "Export DXF" : "Export DWG"),
            Filter = Loc.T(kind == "dxf" ? "DXF (*.dxf)|*.dxf" : "DWG (*.dwg)|*.dwg"),
            FileName = doc.Name + NativeFile.KindExt(kind),
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            Dxf.ExportFile(doc.Drawing, dlg.FileName);
            AppLog.Info($"Exported drawing: {dlg.FileName}");
            _cmdLine.Log(Loc.F("Exported {0}", Path.GetFileName(dlg.FileName)), "muted");
        }
        catch (Exception ex)
        {
            AppLog.Error($"Could not export drawing: {dlg.FileName}", ex);
            _cmdLine.Log(Loc.F("Could not export the file. {0}", ex.Message), "error");
        }
    }

    // Export and plot --------------------------------------------------------

    private void ExportDialogCommand()
    {
        var doc = _doc;
        if (doc == null) return;
        var choice = ExportDialog.Show(this);
        if (choice == null) return;
        if (choice.Kind == "dxf")
        {
            ExportAs("dxf");
            return;
        }
        if (choice.Kind == "dwg")
        {
            ExportAs("dwg");
            return;
        }
        var area = PlotRecord.AreaFor(choice.AreaMode, null, () => _cam.Bounds(), doc.Ed.Index);
        Toast("Exporting...");
        try
        {
            var items = PlotRecord.RecordDrawing(doc.Drawing, doc.Ed.Index,
                Plot.ExportTolerance(choice.Kind, area, choice.PngWidth), area);
            byte[] bytes;
            var ext = choice.Kind;
            if (choice.Kind == "svg")
            {
                bytes = Encoding.UTF8.GetBytes(SvgExport.ExportSvg(items, new PlotSettings
                {
                    Area = area,
                    Monochrome = choice.Monochrome,
                    Lineweights = choice.Lineweights,
                    Background = choice.Background,
                    Width = 1600,
                }));
            }
            else if (choice.Kind == "png")
            {
                var w = Math.Max(100, Math.Min(16000, choice.PngWidth > 0 ? choice.PngWidth : 2400));
                var aw = area[2] - area[0];
                if (aw == 0) aw = 1;
                var ah = area[3] - area[1];
                if (ah == 0) ah = 1;
                bytes = PlotRaster.ExportPng(items, new PlotSettings
                {
                    Width = w,
                    Height = Math.Max(100, Math.Round(w * ah / aw)),
                    Area = area,
                    Monochrome = choice.Monochrome,
                    Lineweights = choice.Lineweights,
                    Background = choice.Background,
                    Margin = 20,
                });
            }
            else
            {
                var paper = Plot.Aw4(area);
                bytes = PdfExport.ExportPdf(items, new PlotSettings
                {
                    Paper = paper.Id,
                    Orientation = paper.Orientation,
                    Area = area,
                    Units = doc.Drawing.Header.Units,
                    Monochrome = choice.Monochrome,
                    Lineweights = choice.Lineweights,
                    Title = doc.Name,
                });
            }
            using var dlg = new SaveFileDialog
            {
                Title = Loc.F("Export {0}", ext.ToUpperInvariant()),
                Filter = ext switch
                {
                    "svg" => Loc.T("SVG image (*.svg)|*.svg"),
                    "png" => Loc.T("PNG image (*.png)|*.png"),
                    _ => Loc.T("PDF document (*.pdf)|*.pdf"),
                },
                FileName = doc.Name + "." + ext,
            };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            File.WriteAllBytes(dlg.FileName, bytes);
            _cmdLine.Log(Loc.F("Exported {0}", Path.GetFileName(dlg.FileName)), "muted");
            Toast("Export complete");
        }
        catch (Exception ex)
        {
            AppLog.Error("Could not export the drawing.", ex);
            _cmdLine.Log(Loc.F("Could not export the drawing. {0}", ex.Message), "error");
        }
    }

    private async Task PlotCommandAsync()
    {
        var doc = _doc;
        if (doc == null) return;
        var st = PlotStore.Load();
        st.Window ??= doc.PlotWindow;
        if (st.AreaMode == "window" && st.Window == null) st.AreaMode = "extents";
        for (;;)
        {
            var result = PlotDialog.Show(this, doc.Ed, () => _cam.Bounds(), st);
            PlotStore.Save(st);
            doc.PlotWindow = st.Window;
            if (result == null) return;
            if (result == "pick")
            {
                // A command still running would drop the window prompt as it unwinds.
                if (_editor.Busy) _editor.CancelAll();
                var a = await _editor.GetPoint("First corner of plot window", new AskOpts { NoSnap = false });
                if (a?.Point is { } pa && a.Option == null)
                {
                    var b = await _editor.GetPoint("Opposite corner", new AskOpts
                    {
                        Rubber = false,
                        OnMove = p => _editor.Window = new WindowBox { X1 = pa.X, Y1 = pa.Y, X2 = p.X, Y2 = p.Y },
                    });
                    _editor.Window = null;
                    _editor.DrawOverlay();
                    if (b?.Point is { } pb && b.Option == null)
                        st.Window = doc.PlotWindow =
                        [
                            Math.Min(pa.X, pb.X), Math.Min(pa.Y, pb.Y),
                            Math.Max(pa.X, pb.X), Math.Max(pa.Y, pb.Y),
                        ];
                }
                st.AreaMode = "window";
                continue;
            }
            if (result == "print") PrintPlot(doc, st);
            else SavePlot(doc, st, result);
            return;
        }
    }

    private static PlotSettings JobSettings(Doc doc, PlotState st, double[] area) => new()
    {
        Paper = st.Paper,
        Orientation = st.Orientation,
        Area = area,
        PaperScale = st.Fit ? null : (st.PaperMm, st.Units),
        Units = doc.Drawing.Header.Units,
        Margins = st.Margins,
        Center = st.Center,
        Monochrome = st.Monochrome,
        Lineweights = st.Lineweights,
        Title = doc.Name,
    };

    private static List<DisplayItem> RecordPlot(Doc doc, PlotSettings s, double[] area)
    {
        var plot = Plot.ComputePlot(s, area);
        // 1.5 mm point markers on the page
        return PlotRecord.RecordDrawing(doc.Drawing, doc.Ed.Index, 0.02 / plot.Scale, area, 1.5 / plot.Scale);
    }

    private void SavePlot(Doc doc, PlotState st, string action)
    {
        var area = PlotRecord.AreaFor(st.AreaMode, st.Window, () => _cam.Bounds(), doc.Ed.Index);
        var s = JobSettings(doc, st, area);
        Toast("Preparing plot...");
        try
        {
            var fine = RecordPlot(doc, s, area);
            byte[] bytes;
            var ext = action;
            if (action == "pdf")
            {
                bytes = PdfExport.ExportPdf(fine, s);
            }
            else
            {
                var png = s.Clone();
                png.Dpi = 200;
                png.Background = "#ffffff";
                bytes = PlotRaster.ExportPng(fine, png);
            }
            using var dlg = new SaveFileDialog
            {
                Title = Loc.T(action == "pdf" ? "Save plot as PDF" : "Save plot as PNG"),
                Filter = Loc.T(action == "pdf" ? "PDF (*.pdf)|*.pdf" : "PNG image (*.png)|*.png"),
                FileName = doc.Name + "." + ext,
            };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            File.WriteAllBytes(dlg.FileName, bytes);
            _cmdLine.Log(Loc.F("Saved {0}", Path.GetFileName(dlg.FileName)), "muted");
            Toast("Plot saved");
        }
        catch (Exception ex)
        {
            AppLog.Error("Could not plot the drawing.", ex);
            _cmdLine.Log(Loc.F("Could not plot the drawing. {0}", ex.Message), "error");
        }
    }

    private void PrintPlot(Doc doc, PlotState st)
    {
        var area = PlotRecord.AreaFor(st.AreaMode, st.Window, () => _cam.Bounds(), doc.Ed.Index);
        var s = JobSettings(doc, st, area);
        Toast("Preparing plot...");
        try
        {
            var fine = RecordPlot(doc, s, area);
            using var print = new PlotPrintDocument(fine, s) { DocumentName = doc.Name };
            using var dlg = new PrintDialog
            {
                Document = print,
                AllowSomePages = false,
                AllowSelection = false,
            };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            print.Print();
            _cmdLine.Log(Loc.F("Sent to printer {0}", print.PrinterSettings.PrinterName), "muted");
            Toast("Sent to printer");
        }
        catch (Exception ex)
        {
            AppLog.Error("Could not print the drawing.", ex);
            _cmdLine.Log(Loc.F("Could not plot the drawing. {0}", ex.Message), "error");
        }
    }

    // Settings ---------------------------------------------------------------

    public bool GetToggle(string key)
    {
        var s = _editor.Settings;
        return key switch
        {
            "grid" => s.Grid,
            "snap" => s.Snap,
            "ortho" => s.Ortho,
            "polar" => s.Polar,
            "osnap" => s.Osnap,
            "otrack" => s.Otrack,
            "dyn" => s.Dyn,
            "lwDisplay" => s.LwDisplay,
            "selPreview" => s.SelPreview,
            "showUcs" => s.ShowUcs,
            "showCmdLine" => s.ShowCmdLine,
            _ => false,
        };
    }

    public void SetSetting(string key, object value)
    {
        var s = _editor.Settings;
        switch (key)
        {
            case "polarInc":
                s.PolarInc = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                break;
            case "snapSpacing":
                s.SnapSpacing = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                break;
            case "gridSpacing":
                s.GridSpacing = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                break;
            case "pickbox":
                s.Pickbox = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                break;
            case "aperture":
                s.Aperture = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                break;
            case "gripSize":
                s.GripSize = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                break;
            case "osnapModes":
                s.OsnapModes = ((IEnumerable<string>)value).ToList();
                break;
            default:
            {
                var b = Convert.ToBoolean(value);
                // Ortho and polar tracking are mutually exclusive.
                if (b && key == "ortho") s.Polar = false;
                else if (b && key == "polar") s.Ortho = false;
                switch (key)
                {
                    case "grid": s.Grid = b; break;
                    case "snap": s.Snap = b; break;
                    case "ortho": s.Ortho = b; break;
                    case "polar": s.Polar = b; break;
                    case "osnap": s.Osnap = b; break;
                    case "otrack": s.Otrack = b; break;
                    case "dyn": s.Dyn = b; break;
                    case "lwDisplay": s.LwDisplay = b; break;
                    case "selPreview": s.SelPreview = b; break;
                    case "showUcs": s.ShowUcs = b; break;
                    case "showCmdLine": s.ShowCmdLine = b; break;
                    case "trackpadPan": s.TrackpadPan = b; break;
                }
                break;
            }
        }
        ApplySettings();
        AppStore.SaveSettings(_editor.Settings);
    }

    internal void ShowSettingsDialog()
    {
        var (book, storage, prefs) = _mail.SettingsSnapshot();
        var actions = new SettingsDialogActions(
            SetSetting, SetThemeMode, SetLanguage,
            GetThreeDSettings, ApplyThreeDSettings,
            owner => DraftingDialog.Show(owner, _editor.Settings, SetSetting),
            book, storage, prefs, _mail.ApplyAccountsFromDialog, _mail.ApplyPreferencesFromDialog,
            AutoStart.IsEnabled, AutoStart.SetEnabled,
            SaveIdleTabMinutes: SaveIdleTabSettings,
            SaveModuleShortcuts: SaveModuleShortcutSettings,
            GetTranslateService: TranslateBackgroundService.IsSettingEnabled,
            SetTranslateService: TranslateBackgroundService.SetEnabled,
            ApplyStartupWindow: ApplyStartupWindowNow);
        var outcome = SettingsDialog.Show(this, _editor.Settings, _themePref, actions);
        if (outcome == SettingsDialogOutcome.DownloadCloud) RunRoamManualAsync(upload: false);
        else if (outcome == SettingsDialogOutcome.UploadCloud) RunRoamManualAsync(upload: true);
    }

    private bool SaveIdleTabSettings(IReadOnlyDictionary<ModuleKind, int> minutes)
    {
        if (!AppStore.SaveIdleTabMinutes(minutes)) return false;
        foreach (var (module, value) in minutes) SetIdleTabMinutes(module, value);
        return true;
    }

    private bool SaveModuleShortcutSettings(
        IReadOnlyDictionary<ModuleKind, Dictionary<ModuleShortcutAction, HotkeyGesture>> shortcuts)
    {
        if (!AppStore.SaveModuleShortcuts(shortcuts)) return false;
        ApplyModuleShortcuts(AppStore.LoadModuleShortcuts());
        return true;
    }

    private void ApplyModuleShortcuts(
        Dictionary<ModuleKind, Dictionary<ModuleShortcutAction, HotkeyGesture>> shortcuts)
    {
        _shortcuts = shortcuts;
        _paint.ApplyShortcuts(shortcuts[ModuleKind.Pic]);
        _pdfs.ApplyShortcuts(shortcuts[ModuleKind.Pdf]);
        DimensionWindow.ApplyShortcutsAll(shortcuts[ModuleKind.Pdf]);
        _mail.ApplyShortcutsFromDialog(shortcuts[ModuleKind.Mail]);
        _erp.ApplyShortcuts(shortcuts[ModuleKind.Erp]);
        _threeD?.ApplyShortcuts(shortcuts[ModuleKind.ThreeD]);
        _title?.Invalidate();
    }

    internal void SetIdleTabMinutes(ModuleKind module, int minutes)
    {
        minutes = AppStore.NormalizeIdleTabMinutes(minutes);
        switch (module)
        {
            case ModuleKind.TwoD: _idleDocMinutes = minutes; break;
            case ModuleKind.Pdf: _pdfs.SetIdleTabMinutes(minutes); break;
            case ModuleKind.Pic: _paint.SetIdleTabMinutes(minutes); break;
            case ModuleKind.ThreeD: _threeD?.SetIdleTabMinutes(minutes); break;
        }
    }

    internal void CheckIdleTabs(DateTime now)
    {
        _idleDocs.Check(now);
        _pdfs.CheckIdleTabs(now);
        _paint.CheckIdleTabs(now);
        _threeD?.CheckIdleTabs(now);
    }

    private ThreeDSettings GetThreeDSettings()
    {
        if (_threeD is { Ready: true } workspace) return workspace.SettingsSnapshot;
        ThreeDDesktop.Install();
        return ThreeDWorkspace.LoadStoredSettings();
    }

    private void ApplyThreeDSettings(ThreeDSettings next)
    {
        if (_threeD is { Ready: true } workspace)
        {
            workspace.ApplyDialogSettings(next);
            return;
        }
        ThreeDDesktop.Install();
        ThreeDWorkspace.SaveStoredSettings(next);
    }

    public void ToggleSetting(string key)
    {
        var cur = GetToggle(key);
        SetSetting(key, !cur);
        var labels = new Dictionary<string, string>
        {
            ["grid"] = "Grid",
            ["snap"] = "Snap",
            ["ortho"] = "Ortho",
            ["polar"] = "Polar tracking",
            ["osnap"] = "Object snap",
            ["otrack"] = "Object snap tracking",
            ["dyn"] = "Dynamic input",
            ["lwDisplay"] = "Lineweight display",
        };
        if (labels.TryGetValue(key, out var label))
            _cmdLine.Log(Loc.F("{0} {1}", Loc.T(label), Loc.T(!cur ? "on" : "off")), "muted");
    }

    private void ApplySettings()
    {
        _painter.Options.Grid = _editor.Settings.Grid;
        _painter.Options.GridSpacing = _editor.Settings.GridSpacing;
        _painter.Options.LwDisplay = _editor.Settings.LwDisplay;
        _editor.DrawOverlay();
        _status.RefreshState();
        _ribbon.RefreshState();
        _canvas.Invalidate();
    }

    // Theme ------------------------------------------------------------------

    public BkCad.App.Chrome.ThemeMode ThemePreference => _themePref;

    public void SetThemeMode(BkCad.App.Chrome.ThemeMode mode)
    {
        ApplyThemePreference(mode);
        AppStore.SaveTheme(mode);
    }

    internal void ApplyThemePreference(BkCad.App.Chrome.ThemeMode mode)
    {
        _themePref = mode;
        ThemeManager.Set(mode);
        ApplyTheme();
    }

    // Language ---------------------------------------------------------------

    public void SetLanguage(Lang lang)
    {
        if (AppWindows.Current is { } windows)
        {
            windows.SetLanguage(lang);
            return;
        }
        AppStore.SaveLanguage(lang);
        if (lang == Loc.Current) return;
        Loc.Set(lang);
        RefreshLanguage();
    }

    /// <summary>Repaints the window for the current UI language (after Loc.Set).</summary>
    internal void RefreshLanguage()
    {
        _cmdLine.ApplyTheme();
        RefreshAll();
        UpdateTitle();
        _title.Invalidate();
        _ribbon.RefreshState();
        _docBar.Invalidate();
        _status.RefreshState();
        _nav.Invalidate();
        _dock.Invalidate();
        _threeD?.Invalidate();
        _pdfs?.OnLanguageChanged();
        _paint?.OnLanguageChanged();
        _mail?.OnLanguageChanged();
        _erp?.OnLanguageChanged();
        _remote?.OnLanguageChanged();
        _title.RefreshThreeD();
        _canvas.Invalidate();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        NativeTheme.TitleBar(Handle, ThemeManager.Active.IsDark);
    }

    private void ApplyTheme()
    {
        ThreeDTheme.SyncChoice(ThemeManager.Mode);
        var theme = ThemeManager.Active;
        if (IsHandleCreated) NativeTheme.TitleBar(Handle, theme.IsDark);
        BackColor = theme.BgApp;
        _workspace.BackColor = ModuleTheme.Ui(ModuleKind.TwoD).BgApp;
        _canvas.BackColor = theme.BgCanvas;
        ApplyRendererTheme(theme.IsDark);
        _overlay.Dark = theme.IsDark;
        _cmdLine.ApplyTheme();
        _title.Invalidate();
        _ribbon.RefreshState();
        _docBar.Invalidate();
        _status.RefreshState();
        _nav.Invalidate();
        _dock.Invalidate();
        _threeD?.OnAppThemeChanged();
        _pdfs?.ApplyTheme(_themePref);
        _paint?.OnAppThemeChanged();
        _mail?.ApplyTheme(_themePref);
        _erp?.ApplyTheme(_themePref);
        _remote?.ApplyTheme(_themePref);
        _title.RefreshThreeD();
        _canvas.Invalidate();
    }

    private void ApplyRendererTheme(bool dark)
    {
        var t = _painter.Theme;
        if (dark)
        {
            t.Bg = new SKColor(0x1f, 0x24, 0x2c);
            t.Fg = new Rgb(255, 255, 255);
            t.GridMinor = new SKColor(255, 255, 255, 11);
            t.GridMajor = new SKColor(255, 255, 255, 26);
            t.AxisX = new SKColor(242, 107, 107, 128);
            t.AxisY = new SKColor(102, 217, 128, 128);
            t.Highlight = new Rgb(92, 153, 255);
        }
        else
        {
            t.Bg = new SKColor(255, 255, 255);
            t.Fg = new Rgb(0, 0, 0);
            t.GridMinor = new SKColor(0, 0, 0, 13);
            t.GridMajor = new SKColor(0, 0, 0, 26);
            t.AxisX = new SKColor(204, 51, 51, 115);
            t.AxisY = new SKColor(38, 153, 77, 115);
            t.Highlight = new Rgb(31, 112, 235);
        }
        t.HoverAlpha = 0.7;
    }

    // Layout -----------------------------------------------------------------

    private void ArrangeChrome()
    {
        var s = ChromeStyle.Scale(this);
        var w = ClientSize.Width;
        var h = ClientSize.Height;
        if (w <= 0 || h <= 0) return;
        _remote.Visible = false;

        if (_pdfMode)
        {
            var titleH = (int)Math.Ceiling(40 * s);
            _title.Visible = true;
            _ribbon.Visible = false;
            _docBar.Visible = false;
            _status.Visible = false;
            _workspace.Visible = false;
            _threeD?.Visible = false;
            _paint.Visible = false;
            _mail.Visible = false;
            _erp.Visible = false;
            _title.SetBounds(0, 0, w, titleH);
            _pdfs.Visible = true;
            _pdfs.SetBounds(0, titleH, w, Math.Max(10, h - titleH));
            _pdfs.BringToFront();
            return;
        }
        _pdfs.Visible = false;

        if (_paintMode)
        {
            var titleH = (int)Math.Ceiling(40 * s);
            _title.Visible = true;
            _ribbon.Visible = false;
            _docBar.Visible = false;
            _status.Visible = false;
            _workspace.Visible = false;
            _threeD?.Visible = false;
            _mail.Visible = false;
            _erp.Visible = false;
            _title.SetBounds(0, 0, w, titleH);
            _paint.Visible = true;
            _paint.SetBounds(0, titleH, w, Math.Max(10, h - titleH));
            _paint.BringToFront();
            return;
        }
        _paint.Visible = false;

        if (_mailMode)
        {
            var titleH = (int)Math.Ceiling(40 * s);
            _title.Visible = true;
            _ribbon.Visible = false;
            _docBar.Visible = false;
            _status.Visible = false;
            _workspace.Visible = false;
            _threeD?.Visible = false;
            _erp.Visible = false;
            _title.SetBounds(0, 0, w, titleH);
            _mail.Visible = true;
            _mail.SetBounds(0, titleH, w, Math.Max(10, h - titleH));
            _mail.BringToFront();
            return;
        }
        _mail.Visible = false;

        if (_erpMode)
        {
            var titleH = (int)Math.Ceiling(40 * s);
            _title.Visible = true;
            _ribbon.Visible = false;
            _docBar.Visible = false;
            _status.Visible = false;
            _workspace.Visible = false;
            _threeD?.Visible = false;
            _title.SetBounds(0, 0, w, titleH);
            _erp.Visible = true;
            _erp.SetBounds(0, titleH, w, Math.Max(10, h - titleH));
            _erp.BringToFront();
            return;
        }
        _erp.Visible = false;

        if (_remoteMode)
        {
            var titleH = (int)Math.Ceiling(40 * s);
            _title.Visible = true;
            _ribbon.Visible = false;
            _docBar.Visible = false;
            _status.Visible = false;
            _workspace.Visible = false;
            _threeD?.Visible = false;
            _title.SetBounds(0, 0, w, titleH);
            _remote.Visible = true;
            _remote.SetBounds(0, titleH, w, Math.Max(10, h - titleH));
            _remote.BringToFront();
            return;
        }

        if (_threeDMode)
        {
            var titleH = (int)Math.Ceiling(40 * s);
            _title.Visible = true;
            _ribbon.Visible = false;
            _docBar.Visible = false;
            _status.Visible = false;
            _workspace.Visible = false;
            _title.SetBounds(0, 0, w, titleH);
            var workspace = EnsureThreeD();
            workspace.Visible = true;
            workspace.SetBounds(0, titleH, w, Math.Max(10, h - titleH));
            workspace.BringToFront();
            return;
        }
        _threeD?.Visible = false;
        _status.Visible = true;
        _workspace.Visible = true;

        var top = 0;
        _title.Visible = !_clean;
        _ribbon.Visible = !_clean;
        _docBar.Visible = !_clean;
        if (!_clean)
        {
            var titleH = (int)Math.Ceiling(40 * s);
            _title.SetBounds(0, top, w, titleH);
            top += titleH;
            var ribbonH = (int)Math.Ceiling((30 + (_ribbon.Collapsed ? 0 : 94)) * s);
            _ribbon.SetBounds(0, top, w, ribbonH);
            top += ribbonH;
            var docH = (int)Math.Ceiling(32 * s);
            _docBar.SetBounds(0, top, w, docH);
            top += docH;
        }
        var statusH = _status.Height;
        _status.SetBounds(0, h - statusH, w, statusH);
        _workspace.SetBounds(0, top, w, Math.Max(10, h - top - statusH));

        var wsW = _workspace.ClientSize.Width;
        var wsH = _workspace.ClientSize.Height;
        var dockW = 0;
        if (_dock.Visible)
        {
            dockW = Math.Min(_dock.Width, Math.Max(10, wsW - 200));
            _dock.SetBounds(wsW - dockW, 0, dockW, wsH);
        }
        var canvasW = Math.Max(10, wsW - dockW);
        _canvas.SetBounds(0, 0, canvasW, wsH);
        _nav.SetBounds(
            Math.Max(0, canvasW - _nav.Width - (int)(12 * s)),
            (int)(12 * s),
            _nav.Width,
            _nav.Height);
        _nav.BringToFront();
        if (_dock.Visible) _dock.BringToFront();
        _canvas.Invalidate();
    }

    public void RibbonHeightChanged() => ArrangeChrome();

    public void ToggleCleanScreen()
    {
        _clean = !_clean;
        ArrangeChrome();
        _cmdLine.Log(_clean
            ? "Clean screen on. Press Ctrl+0 to restore the interface."
            : "Clean screen off", "muted");
    }

    private void CloseFlyoutOrCancel()
    {
        if (_ribbon.CloseFlyout()) return;
        _editor.CancelAll();
        _canvas.Invalidate();
    }

    // Painting ---------------------------------------------------------------

    private void EnsureSurface(int w, int h)
    {
        if (_surface != null && _surface.Canvas.DeviceClipBounds.Width == w && _surface.Canvas.DeviceClipBounds.Height == h)
            return;
        _surface?.Dispose();
        _surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        if (_bitmap == null || _bitmap.PixelWidth != w || _bitmap.PixelHeight != h)
            _bitmap = new System.Windows.Media.Imaging.WriteableBitmap(w, h, 96, 96,
                System.Windows.Media.PixelFormats.Pbgra32, null);
    }

    internal void PaintCanvas(UiGraphics g, Size size)
    {
        var w = size.Width;
        var h = size.Height;
        if (w <= 0 || h <= 0) return;
        var s = ChromeStyle.Scale(_canvas);
        var wCss = w / s;
        var hCss = h / s;
        _cam.SetSize(wCss, hCss);

        if (_doc == null)
        {
            using (var bg = new SolidBrush(ThemeManager.Active.BgCanvas)) g.FillRectangle(bg, 0, 0, w, h);
            PaintStartScreen(g, wCss, hCss, s);
        }
        else
        {
            var dpr = s * _canvas.DeviceDpi / 96.0;
            var wPx = Math.Max(1, (int)Math.Round(wCss * dpr));
            var hPx = Math.Max(1, (int)Math.Round(hCss * dpr));
            EnsureSurface(wPx, hPx);
            _painter.Options.Grid = _editor.Settings.Grid;
            _painter.Options.GridSpacing = _editor.Settings.GridSpacing;
            _painter.Options.LwDisplay = _editor.Settings.LwDisplay;
            _painter.Draw(_surface!.Canvas, _doc.Drawing, dpr, _renderer.Selection, _renderer.Hover,
                DrawPreviews, _renderer.DragMatrix, _renderer.Hidden);
            _editor.DrawOverlay(now: true);
            _overlay.Render(_surface.Canvas, wCss, hCss, dpr);
            _surface.Canvas.Flush();
            using var image = _surface.Snapshot();
            var bmp = _bitmap!;
            bmp.Lock();
            try
            {
                image.ReadPixels(new SKImageInfo(wPx, hPx, SKColorType.Bgra8888, SKAlphaType.Premul),
                    bmp.BackBuffer, bmp.BackBufferStride, 0, 0);
                bmp.AddDirtyRect(new System.Windows.Int32Rect(0, 0, wPx, hPx));
            }
            finally
            {
                bmp.Unlock();
            }
            g.DrawImage(bmp, new RectangleF(0, 0, wCss, hCss));
        }
        _cmdLine.Paint(g, size);
        PaintToasts(g, wCss, s);
    }

    private void DrawPreviews(IDisplaySink sink, EmitContext ctx)
    {
        foreach (var pe in _renderer.Preview)
        {
            var ent = _renderer.PreviewMatrix is { } m ? Transform.TransformEntity(pe, m) : pe;
            foreach (var item in _painter.RecordEntity(ent, ctx))
            {
                switch (item)
                {
                    case LineItem l:
                        sink.Line(l.Pts, l.Closed, l.Style);
                        break;
                    case FillItem f:
                        sink.Fill(f.Rings, f.Style);
                        break;
                }
            }
        }
    }

    private void PaintStartScreen(UiGraphics g, float cw, float ch, float s)
    {
        var theme = ThemeManager.Active;
        var st = g.Save();
        g.ScaleTransform(s, s);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
        _startRects.Clear();

        var titleFont = ChromeStyle.Ui(15, bold: true);
        ChromeStyle.Text(g, "No drawing open", titleFont, theme.Fg,
            new RectangleF(0, ch / 2 - 52, cw, 24), StringAlignment.Center);

        var buttons = new (string Label, string Icon, bool Primary, Action Run)[]
        {
            ("New drawing", "file-plus", true, NewDrawing),
            ("Open", "folder-open", false, () => OpenFile()),
            ("Sample drawing", "file-text", false, OpenSample),
        };
        var font = ChromeStyle.Ui(12);
        var widths = buttons
            .Select(b => ChromeStyle.Measure(g, b.Label, font).Width + 16 + 8 + 16 + 16)
            .ToArray();
        var total = widths.Sum() + (buttons.Length - 1) * 8;
        var x = (cw - total) / 2;
        var y = ch / 2 - 18;
        for (var i = 0; i < buttons.Length; i++)
        {
            var (label, icon, primary, run) = buttons[i];
            var box = new RectangleF(x, y, widths[i], 30);
            ChromeStyle.Box(g, box, 6, primary ? theme.AccentStrong : theme.BgPanel,
                primary ? theme.AccentStrong : theme.Border);
            var fg = primary ? Color.White : theme.Fg;
            ChromeStyle.Icon(g, icon, new RectangleF(box.X + 10, box.Y + 7, 16, 16), fg);
            ChromeStyle.Text(g, label, font, fg,
                new RectangleF(box.X + 34, box.Y, box.Width - 34, box.Height));
            _startRects.Add((box, run));
            x += widths[i] + 8;
        }
        g.Restore(st);
    }

    private void PaintToasts(UiGraphics g, float cw, float s)
    {
        if (_toasts.Count == 0) return;
        var theme = ThemeManager.Active;
        var st = g.Save();
        g.ScaleTransform(s, s);
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
        var y = 16f;
        var font = ChromeStyle.Ui(12);
        foreach (var t in _toasts)
        {
            var tw = ChromeStyle.Measure(g, t.Text, font).Width + 28;
            var box = new RectangleF((cw - tw) / 2, y, tw, 32);
            ChromeStyle.Box(g, box, 6, theme.BgElev, t.Error ? theme.Danger : theme.BorderStrong);
            ChromeStyle.Text(g, t.Text, font, t.Error ? theme.Danger : theme.Fg, box, StringAlignment.Center);
            y += 38;
        }
        g.Restore(st);
    }

    internal void InvalidateCanvas() => _canvas.Invalidate();

    // Pointer ----------------------------------------------------------------

    internal bool NoDocument => _doc == null;
    internal bool PanningActive => _panning;

    internal void PointerDown(PointerInfo info)
    {
        if (_doc != null) _editor.PointerDown(info);
    }

    internal void PointerMove(PointerInfo info)
    {
        if (_doc != null) _editor.PointerMove(info);
    }

    internal void PointerUp(PointerInfo info)
    {
        if (_doc != null) _editor.PointerUp(info);
    }

    internal void PointerDoubleClick(PointerInfo info)
    {
        if (_doc != null) _editor.DoubleClick(info);
    }

    internal void WheelAt(PointerInfo info)
    {
        if (_doc != null) _editor.Wheel(info);
    }

    internal void ContextMenuAt(PointF css)
    {
        if (_doc != null) _editor.ContextMenuAt(css.X, css.Y);
    }

    internal void PointerLeave()
    {
        if (_doc != null) _editor.PointerLeave("mouse");
    }

    internal bool CmdLineDown(PointF css) => _cmdlineDown = _cmdLine.MouseDown(css);

    internal bool TakeCmdLineDown()
    {
        var v = _cmdlineDown;
        _cmdlineDown = false;
        return v;
    }

    internal void CmdLineOver(PointF css) => _cmdLine.MouseMove(css);

    internal bool CmdLineWheel(int delta) => _cmdLine.Wheel(delta);

    internal void StartScreenClick(PointF css)
    {
        foreach (var (rect, run) in _startRects)
        {
            if (!rect.Contains(css)) continue;
            run();
            return;
        }
    }

    // Keyboard ---------------------------------------------------------------

    internal void CanvasKeyDown(KeyEventArgs e)
    {
        switch (e.KeyCode)
        {
            case Keys.Delete:
                e.SuppressKeyPress = true;
                if (_doc != null && !_editor.Busy && _editor.Selection.Count > 0)
                    RunNamedCommand("ERASE");
                return;
            case Keys.Enter:
                e.SuppressKeyPress = true;
                _cmdLine.Submit();
                return;
            case Keys.Left:
            case Keys.Right:
            case Keys.Up:
            case Keys.Down:
            {
                e.SuppressKeyPress = true;
                var step = (e.Shift ? 200 : 60);
                var dx = e.KeyCode == Keys.Left ? step : e.KeyCode == Keys.Right ? -step : 0;
                var dy = e.KeyCode == Keys.Up ? step : e.KeyCode == Keys.Down ? -step : 0;
                _cam.PanBy(dx, dy);
                _editor.ViewChanged();
                return;
            }
        }
    }

    internal void CanvasKeyPress(KeyPressEventArgs e)
    {
        var ch = e.KeyChar;
        if (ch == ' '
            && !_cmdLine.InputFocused
            && _editor.SpaceSubmits && !_editor.Busy)
        {
            e.Handled = true;
            _cmdLine.Submit();
            return;
        }
        if (char.IsControl(ch)) return;
        e.Handled = true;
        _cmdLine.TypeChar(ch);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (_pdfMode)
        {
            var pk = keyData & Keys.KeyCode;
            var pc = (keyData & Keys.Control) != 0;
            var pa = (keyData & Keys.Alt) != 0;
            if (pc && !pa && pk == Keys.Tab) { _pdfs.Cycle((keyData & Keys.Shift) != 0 ? -1 : 1); return true; }
            if (pc && !pa && pk == Keys.K) { OpenSearch(); return true; }
            if (!pc && !pa && pk == Keys.F1) { ShowHelp(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }
        if (_paintMode)
        {
            if (_paint.HandleKey(keyData)) return true;
            var pk = keyData & Keys.KeyCode;
            var pc = (keyData & Keys.Control) != 0;
            var pa = (keyData & Keys.Alt) != 0;
            if (pc && !pa && pk == Keys.K) { OpenSearch(); return true; }
            if (!pc && !pa && pk == Keys.F1) { ShowHelp(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }
        if (_mailMode) return base.ProcessCmdKey(ref msg, keyData);
        if (_erpMode)
        {
            var pk = keyData & Keys.KeyCode;
            var pc = (keyData & Keys.Control) != 0;
            var pa = (keyData & Keys.Alt) != 0;
            if (pc && !pa && pk == Keys.K) { OpenSearch(); return true; }
            if (!pc && !pa && pk == Keys.F1) { ShowHelp(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }
        if (_remoteMode)
        {
            if (_remote.HandleKey(keyData)) return true;
            var pk = keyData & Keys.KeyCode;
            var pc = (keyData & Keys.Control) != 0;
            var pa = (keyData & Keys.Alt) != 0;
            if (pc && !pa && pk == Keys.K) { OpenSearch(); return true; }
            if (!pc && !pa && pk == Keys.F1) { ShowHelp(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }
        if (_threeDMode)
        {
            if (_title.SearchFocused) return base.ProcessCmdKey(ref msg, keyData);
            if (_threeD!.HandleKey(keyData)) return true;
            return base.ProcessCmdKey(ref msg, keyData);
        }
        var key = keyData & Keys.KeyCode;
        var ctrl = (keyData & Keys.Control) != 0;
        var shift = (keyData & Keys.Shift) != 0;
        var alt = (keyData & Keys.Alt) != 0;

        if (key == Keys.Escape)
        {
            if (_textEditor != null && _textEditor.Focused) return base.ProcessCmdKey(ref msg, keyData);
            if (_cmdLine.InputFocused)
            {
                _cmdLine.Cancel();
                return true;
            }
            CloseFlyoutOrCancel();
            return true;
        }

        // Typing in the command line keeps C/X/V/A for the text box itself
        // (the reference's inCmd guard).
        if (ctrl && !alt && key is (Keys.C or Keys.X or Keys.V or Keys.A)
            && _cmdLine.InputFocused && _cmdLine.Input.TextLength > 0)
            return base.ProcessCmdKey(ref msg, keyData);
        var twoDShortcuts = _shortcuts[ModuleKind.TwoD];
        if (ModuleShortcuts.Matches(twoDShortcuts, ModuleShortcutAction.Undo, keyData))
        {
            Undo();
            return true;
        }
        if (ModuleShortcuts.Matches(twoDShortcuts, ModuleShortcutAction.Redo, keyData))
        {
            Redo();
            return true;
        }
        if (ModuleShortcuts.Matches(twoDShortcuts, ModuleShortcutAction.Save, keyData))
        {
            if (_doc != null) SaveDrawing(_doc, saveAs: false);
            return true;
        }
        if (ModuleShortcuts.Matches(twoDShortcuts, ModuleShortcutAction.SaveAs, keyData))
        {
            if (_doc != null) SaveDrawing(_doc, saveAs: true);
            return true;
        }
        if (keyData == (Keys.Control | Keys.Shift | Keys.Z) &&
            twoDShortcuts[ModuleShortcutAction.Redo] == ModuleShortcuts.Default(ModuleKind.TwoD, ModuleShortcutAction.Redo))
        {
            Redo();
            return true;
        }

        if (ctrl && !alt)
        {
            switch (key)
            {
                case Keys.C:
                    RunWhenIdle(shift ? "COPYBASE" : "COPYCLIP");
                    return true;
                case Keys.X:
                    RunWhenIdle("CUTCLIP");
                    return true;
                case Keys.V:
                    if (_editor.Busy)
                    {
                        // At a prompt, Paste brings text from the clipboard
                        // (coordinates, a value) to the command line instead of
                        // pasting objects, which would cancel the command.
                        _cmdLine.RevealForTyping();
                        _cmdLine.Input.Paste();
                        return true;
                    }
                    RunWhenIdle("PASTECLIP");
                    return true;
                case Keys.A:
                    RunWhenIdle("SELECTALL");
                    return true;
                case Keys.O:
                    OpenFile();
                    return true;
                case Keys.N:
                    NewDrawing();
                    return true;
                case Keys.P:
                    RunNamedCommand("PLOT");
                    return true;
                case Keys.K:
                    OpenSearch();
                    return true;
                case Keys.D1:
                    TogglePanel("properties");
                    return true;
                case Keys.D9:
                    ToggleSetting("showCmdLine");
                    return true;
                case Keys.D0:
                    ToggleCleanScreen();
                    return true;
                case Keys.Oemplus:
                case Keys.Add:
                    _editor.ZoomBy(1.6);
                    return true;
                case Keys.OemMinus:
                case Keys.Subtract:
                    _editor.ZoomBy(1 / 1.6);
                    return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }
        if (!ctrl && !alt)
        {
            switch (key)
            {
                case Keys.F1:
                    RunNamedCommand("HELP");
                    return true;
                case Keys.F2:
                    _cmdLine.ToggleHistory();
                    return true;
                case Keys.F3:
                    ToggleSetting("osnap");
                    return true;
                case Keys.F7:
                    ToggleSetting("grid");
                    return true;
                case Keys.F8:
                    ToggleSetting("ortho");
                    return true;
                case Keys.F9:
                    ToggleSetting("snap");
                    return true;
                case Keys.F10:
                    ToggleSetting("polar");
                    return true;
                case Keys.F11:
                    ToggleSetting("otrack");
                    return true;
                case Keys.F12:
                    ToggleSetting("dyn");
                    return true;
            }
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void RunWhenIdle(string name)
    {
        if (_editor.Busy) return;
        RunNamedCommand(name);
    }

    // Shell commands ---------------------------------------------------------

    internal void RunNamedCommand(string name, object? args = null)
    {
        var def = _editor.Find(name);
        if (def == null)
        {
            _cmdLine.Log(Loc.F("{0}: this command is not available yet.", name), "muted");
            return;
        }
        if (def.NeedsDoc && _doc == null)
        {
            _cmdLine.Log(Loc.F("{0}: open or create a drawing first.", Loc.T(def.Label ?? def.Name)), "muted");
            return;
        }
        _ = _editor.RunAsync(def, args);
    }

    public void RunCommand(string name, object? args) => RunNamedCommand(name, args);

    public void RunAppCommand(string name)
    {
        if (name == "NEW_WINDOW")
        {
            AppWindows.Current?.NewWindow();
            return;
        }
        if (name == "OPEN_SAMPLE")
        {
            OpenSample();
            return;
        }
        if (name == "CHECK_UPDATES")
        {
            _ = UpdateService.CheckNowAsync(this);
            return;
        }
        if (name == "ABOUT")
        {
            ShowAboutApp();
            return;
        }
        if (_pdfMode && name is "OPEN" or "CLOSE" or "SAVE")
        {
            RunPdfCommand(name);
            return;
        }
        if (_paintMode && name is "OPEN" or "CLOSE" or "SAVE")
        {
            RunPaintCommand(name);
            return;
        }
        RunNamedCommand(name);
    }

    private void RunPdfCommand(string name)
    {
        switch (name)
        {
            case "OPEN": _pdfs.OpenFromDialog(true); break;
            case "CLOSE": _ = _pdfs.CloseActiveAsync(); break;
            case "SAVE": _ = _pdf.SaveCommandAsync(); break;
        }
    }

    private void RunPaintCommand(string name)
    {
        switch (name)
        {
            case "OPEN": _paint.OpenPicture(); break;
            case "CLOSE": _paint.CloseActiveWindow(); break;
            case "SAVE": _paint.Save(); break;
        }
    }

    private void ShowAboutApp()
    {
        using var dlg = new AboutAppDialog();
        dlg.ShowDialog(this);
    }

    internal Task RunAppCommand(string method, object? args)
    {
        switch (method)
        {
            case "newDrawing":
                NewDrawing();
                break;
            case "closeDrawing":
                if (_doc != null) _ = CloseDocAsync(_doc);
                break;
            case "open":
                OpenFile();
                break;
            case "save":
                if (_doc != null) SaveDrawing(_doc, saveAs: false);
                break;
            case "saveAs":
                if (_doc != null) SaveDrawing(_doc, saveAs: true);
                break;
            case "importFile":
                OpenFile("Import DXF or DWG", "DXF/DWG (*.dxf;*.dwg)|*.dxf;*.dwg|DXF (*.dxf)|*.dxf|DWG (*.dwg)|*.dwg");
                break;
            case "exportDxf":
                ExportAs("dxf");
                break;
            case "exportDwg":
                ExportAs("dwg");
                break;
            case "exportDialog":
                ExportDialogCommand();
                break;
            case "plotDialog":
                return PlotCommandAsync();
            case "toggleProperties":
                TogglePanel("properties");
                break;
            case "toggleLayers":
                TogglePanel("layers");
                break;
            case "toggleBlocks":
                TogglePanel("blocks");
                break;
            case "toggleCleanScreen":
                ToggleCleanScreen();
                break;
            case "ltscalePrompt":
                PromptLtScale();
                break;
            case "toggleSetting" when args is string key:
                ToggleSetting(key);
                break;
            case "unitsDialog":
                if (_doc != null) UnitsDialog.Show(this, _doc.Drawing);
                break;
            case "settingsDialog":
                ShowSettingsDialog();
                break;
            case "draftingDialog":
                DraftingDialog.Show(this, _editor.Settings, SetSetting);
                break;
            case "textStylesDialog":
                if (_doc != null) StyleDialog.Show(this, _doc.Drawing, dim: false);
                break;
            case "dimStylesDialog":
                if (_doc != null) StyleDialog.Show(this, _doc.Drawing, dim: true);
                break;
            case "linetypesDialog":
                if (_doc != null) LinetypesDialog.Show(this, _doc.Drawing);
                break;
            case "quickSelect":
                if (_doc != null) QuickSelectDialog.Show(this, _editor, msg => _cmdLine.Log(msg, "muted"));
                break;
            case "purge":
                if (_doc != null) PurgeDialog.Show(this, _doc.Drawing, Toast);
                break;
            case "help":
                HelpDialog.Show(this, CommandRegistry.CommandList(_editor.Commands));
                break;
            case "shortcuts":
                ShortcutsDialog.Show(this);
                break;
            default:
                _cmdLine.Log(Loc.F("{0}: this dialog is not available yet.", method), "muted");
                break;
        }
        return Task.CompletedTask;
    }

    public void Toast(string text) => ShowToast(text, error: false);

    private void ShowToast(string text, bool error)
    {
        _toasts.Add((text, DateTime.UtcNow.AddSeconds(2.6), error));
        if (_toasts.Count > 3) _toasts.RemoveAt(0);
        _toastTimer.Stop();
        _toastTimer.Start();
        _canvas.Invalidate();
    }

    internal void ReloadRoamedConfig(RoamApplyResult applied)
    {
        if (applied.Settings)
        {
            _editor.Settings = AppStore.LoadSettings();
            ApplySettings();
        }
        if (applied.Mail) _mail.ReloadAccountsFromStore();
        if (applied.ThreeDSettings && _threeD is { Ready: true } workspace)
            workspace.ApplyDialogSettings(ThreeDDesktop.LoadThreeDSettings());
        if (applied.ModuleShortcuts) ApplyModuleShortcuts(AppStore.LoadModuleShortcuts());
    }

    /// <summary>Settles a mail storage folder that arrived through roaming (may prompt on this window).</summary>
    internal void ResolveRoamedMailStorage() => _mail.ResolveRoamedStorage();

    /// <summary>Shows a roaming notice in the active workspace (a page toast while ERP is showing).</summary>
    internal void NotifyRoam(string text)
    {
        if (_erpMode)
        {
            _erp.ShowNotice(text);
            return;
        }
        if (_remoteMode)
        {
            _remote.ShowNotice(text);
            return;
        }
        Toast(text);
    }

    /// <summary>Manual upload/download from the ERP Tools menu and Options &gt; General.</summary>
    internal async void RunRoamManualAsync(bool upload)
    {
        if (!ErpSessionUi.Connected)
        {
            NotifyRoam(ErpSessionUi.RoamHint);
            return;
        }
        RoamManualResult result;
        try
        {
            result = upload ? await RoamService.Shared.UploadNowAsync() : await RoamService.Shared.DownloadNowAsync();
        }
        catch (Exception ex)
        {
            AppLog.Error("Manual configuration sync failed.", ex);
            result = RoamManualResult.Failed;
        }
        if (IsDisposed) return;
        var text = result switch
        {
            RoamManualResult.Ok => Loc.T(upload ? "Configuration uploaded to the cloud." : "Configuration downloaded from the cloud."),
            RoamManualResult.NotConnected => ErpSessionUi.RoamHint,
            RoamManualResult.NoCloudConfig => Loc.T("No configuration is saved in the cloud yet."),
            _ => Loc.T("Could not upload or download the configuration. Check the network and try again."),
        };
        MessageBox.Show(this, text, "BkCad", MessageBoxButtons.OK,
            result == RoamManualResult.Ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
    }

    /// <summary>Manual "Get WireGuard config for this PC" from every workspace's Tools menu.</summary>
    internal async void RunWireGuardProvisionAsync()
    {
        if (!ErpSessionUi.Connected)
        {
            NotifyRoam(ErpSessionUi.WireGuardHint);
            return;
        }
        WireGuardProvisionResult? result;
        try
        {
            result = await WireGuardProvisioner.Shared.TryRunAsync(manual: true);
        }
        catch (Exception ex)
        {
            AppLog.Error("Manual WireGuard provisioning failed.", ex);
            result = null;
        }
        if (IsDisposed) return;
        if (result is not null) AppWindows.Current?.ObserveManualWireGuardProvision(result);
        NotifyRoam(result?.Message ?? Loc.T("WireGuard provisioning failed. Check the network and try again."));
    }

    /// <summary>Manual reconnect/disconnect of the built-in tunnel from every workspace's Tools menu.</summary>
    internal async void RunWireGuardTunnelAsync(bool connect)
    {
        string message;
        try
        {
            if (connect)
            {
                var saved = WireGuardSavedConfig.Latest();
                message = saved == null
                    ? Loc.T("No saved WireGuard configuration was found for this PC. Use \"Get WireGuard config for this PC\" first.")
                    : (await WireGuardTunnelController.Shared.ApplyAsync(saved.Value.Name, saved.Value.Config)).Message;
            }
            else
            {
                message = (await WireGuardTunnelController.Shared.DisconnectAllAsync()).Message;
            }
            AppWindows.Current?.SetWireGuardManualPause(!connect);
        }
        catch (Exception ex)
        {
            AppLog.Error("Manual WireGuard tunnel action failed.", ex);
            message = Loc.T("The BkCad tunnel operation failed. Try again.");
        }
        if (IsDisposed) return;
        NotifyRoam(message);
    }

    public void OpenSearch()
    {
        if (_pdfMode || _paintMode || _mailMode || _erpMode || _remoteMode)
        {
            var action = CommandPaletteForm.ShowMenuCommands(this, FlattenTitleMenus());
            action?.Invoke();
            return;
        }
        var name = CommandPaletteForm.ShowCommands(this, _editor);
        if (name == null) return;
        RunNamedCommand(name);
    }

    /// <summary>The title bar's help button (F1): help for the active workspace.</summary>
    public void ShowHelp()
    {
        if (_pdfMode || _paintMode || _mailMode || _erpMode || _remoteMode)
        {
            var action = CommandPaletteForm.ShowMenuCommands(this, FlattenTitleMenus());
            action?.Invoke();
            return;
        }
        if (ShowingThreeD)
        {
            _threeD!.Commands.Run("shortcuts");
            return;
        }
        RunNamedCommand("HELP");
    }

    internal void FocusThreeDSearch() => _title.FocusThreeDSearch();

    public void PromptTextHeight()
    {
        var hd = _doc?.Drawing.Header;
        if (hd == null) return;
        var text = PromptDialog.Show(this, "Text height", "Height in drawing units",
            hd.TextHeight.ToString(CultureInfo.InvariantCulture),
            v => double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d > 0);
        if (text == null) return;
        ApplyStyle("textHeight", double.Parse(text, CultureInfo.InvariantCulture));
    }

    private void PromptLtScale()
    {
        var d = _doc?.Drawing;
        if (d == null) return;
        var text = PromptDialog.Show(this, "Global linetype scale", "Linetype scale",
            d.Header.Ltscale.ToString(CultureInfo.InvariantCulture),
            v => double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var x) && x > 0);
        if (text == null) return;
        var value = double.Parse(text, CultureInfo.InvariantCulture);
        d.Transaction("Linetype scale", () => d.UpdateHeader(h => h.Ltscale = value));
    }

    // Host callbacks ---------------------------------------------------------

    public Form HostForm => this;
    public CadEditor Ed => _editor;
    public Drawing? ActiveDrawing => _doc?.Drawing;
    public Control InputParent => _canvas;

    public CommandDef? FindCommand(string name) => _editor.Find(name);

    public void FocusDrawing() => _canvas.Focus();

    public void FocusCanvas() => _canvas.Focus();

    public void Redraw() => _canvas.Invalidate();

    public void SubmitLine(string text)
    {
        _cmdLine.Input.Text = text;
        _cmdLine.Submit();
        _canvas.Focus();
    }

    // Properties and styles --------------------------------------------------

    public void ApplyProperty(string key, object? value)
    {
        var d = _doc?.Drawing;
        if (d == null) return;
        if (_editor.Selection.Count > 0)
        {
            var ids = _editor.Selection.ToList();
            d.Transaction(Loc.F("Change {0}", Loc.T(key)), () =>
            {
                foreach (var id in ids)
                {
                    var cur = d.Get(id);
                    if (cur == null) continue;
                    var next = cur.Clone();
                    switch (key)
                    {
                        case "color":
                            next.Color = Convert.ToInt32(value);
                            break;
                        case "linetype":
                            next.Linetype = (string)value!;
                            break;
                        case "lineweight":
                            next.Lineweight = Convert.ToInt32(value);
                            break;
                        case "layer":
                            next.Layer = (string)value!;
                            break;
                        default:
                            return;
                    }
                    d.Replace(id, next);
                }
            });
        }
        else
        {
            d.Transaction(Loc.F("Current {0}", Loc.T(key)), () => d.UpdateHeader(h =>
            {
                switch (key)
                {
                    case "color":
                        h.Ccolor = Convert.ToInt32(value);
                        break;
                    case "linetype":
                        h.Cltype = (string)value!;
                        break;
                    case "lineweight":
                        h.Clweight = Convert.ToInt32(value);
                        break;
                    case "layer":
                        h.Clayer = (string)value!;
                        break;
                }
            }));
        }
        _canvas.Focus();
    }

    void IPropertiesHost.ApplyCurrentProperty(string key, object? value) => ApplyProperty(key, value);

    public void ApplyStyle(string kind, object? value)
    {
        var d = _doc?.Drawing;
        if (d == null) return;
        d.Transaction(Loc.T("Change style"), () =>
        {
            d.UpdateHeader(h =>
            {
                switch (kind)
                {
                    case "textStyle":
                        h.TextStyle = (string)value!;
                        break;
                    case "dimStyle":
                        h.DimStyle = (string)value!;
                        break;
                    case "textHeight":
                        h.TextHeight = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                        break;
                }
            });
            if (_editor.Selection.Count == 0) return;
            foreach (var id in _editor.Selection.ToList())
            {
                var e = d.Get(id);
                if (e == null) continue;
                if (kind == "textHeight" && e is TextEntity or MTextEntity)
                {
                    var next = e.Clone();
                    if (next is TextEntity t) t.H = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                    else if (next is MTextEntity m) m.H = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                    d.Replace(id, next);
                }
                else if (kind == "textStyle" && e is TextEntity or MTextEntity)
                {
                    var next = e.Clone();
                    if (next is TextEntity t) t.Style = (string)value!;
                    else if (next is MTextEntity m) m.Style = (string)value!;
                    d.Replace(id, next);
                }
                else if (kind == "dimStyle" && e is DimensionEntity or LeaderEntity)
                {
                    var next = e.Clone();
                    if (next is DimensionEntity dim) dim.Style = (string)value!;
                    else if (next is LeaderEntity l) l.Style = (string)value!;
                    d.Replace(id, next);
                }
            }
        });
        _canvas.Focus();
    }

    public void SetCurrentLayer(string name) => _layerModel.SetCurrentLayer(name);

    public void SetLayerProp(string name, string prop, bool value)
    {
        var d = _doc?.Drawing;
        if (d == null) return;
        var l = d.Layers.GetValueOrDefault(name);
        if (l == null) return;
        if (prop == "frozen" && value && name == d.Header.Clayer)
        {
            ShowToast("The current layer cannot be frozen.", error: true);
            return;
        }
        var next = l.Clone();
        switch (prop)
        {
            case "on":
                next.On = value;
                break;
            case "frozen":
                next.Frozen = value;
                break;
            default:
                next.Locked = value;
                break;
        }
        d.Transaction("Layer properties", () => d.SetTable(TableKind.Layers, name, next));
    }

    public Task<int?> PickColor(int? current) =>
        Task.FromResult(AciColorPicker.Pick(this, current));

    // Doc tabs (IDocBarHost) -------------------------------------------------

    IReadOnlyList<DocTabInfo> IDocBarHost.DocTabs =>
        _docs.Select(d => new DocTabInfo(d.Name, d.Drawing.Modified, ReferenceEquals(d, _doc), d.Drawing)).ToList();

    public void ActivateDoc(int index)
    {
        if (index < 0 || index >= _docs.Count) return;
        Activate(_docs[index]);
    }

    public void CloseDoc(int index)
    {
        if (index < 0 || index >= _docs.Count) return;
        _ = CloseDocAsync(_docs[index]);
    }

    public void SaveDoc(int index)
    {
        if (index < 0 || index >= _docs.Count) return;
        SaveDrawing(_docs[index], saveAs: false);
    }

    public void SaveDocAs(int index)
    {
        if (index < 0 || index >= _docs.Count) return;
        SaveDrawing(_docs[index], saveAs: true);
    }

    public void CloseOtherDocs(int index)
    {
        if (index < 0 || index >= _docs.Count) return;
        _ = CloseOthersAsync(_docs[index]);
    }

    public void CloseAllDocs() => _ = CloseAllDocsAsync();

    private async Task<bool> CloseAllDocsAsync()
    {
        foreach (var d in _docs.ToArray())
        {
            if (!_docs.Contains(d)) continue;
            if (!await CloseDocAsync(d)) return false;
        }
        return true;
    }

    private async Task CloseOthersAsync(Doc keep)
    {
        foreach (var d in _docs.ToList())
            if (!ReferenceEquals(d, keep)) await CloseDocAsync(d);
    }

    public void NewDoc() => NewDrawing();

    public void DetachDoc(int index, Point? screenPoint)
    {
        if (index < 0 || index >= _docs.Count) return;
        if (AppWindows.Current is not { } windows) return;
        var doc = _docs[index];
        MainForm target;
        try
        {
            target = windows.OpenDetachedWindow(screenPoint, this);
        }
        catch (Exception ex)
        {
            AppLog.Error("Could not open a new window for the detached drawing.", ex);
            ShowToast("Could not open a new window.", error: true);
            return;
        }
        var wasActive = ReferenceEquals(_doc, doc);
        if (wasActive)
        {
            if (_editor.Busy) _editor.CancelAll();
            doc.View = (_cam.Cx, _cam.Cy, _cam.Scale);
            _editor.Detach();
            _doc = null;
        }
        var i = _docs.IndexOf(doc);
        doc.Watch.Dispose();
        _docs.RemoveAt(i);
        _idleDocs.Forget(doc);
        if (_autosaveTimers.Remove(doc.Id, out var timer))
        {
            timer.Stop();
            timer.Dispose();
        }
        doc.AutosaveRun = null;
        doc.AutosaveNext = null;
        doc.Recorded = false;
        doc.RecModified = null;
        if (wasActive)
        {
            var next = _docs.Count > 0 ? _docs[Math.Min(i, _docs.Count - 1)] : null;
            if (next != null) Activate(next);
            else ShowStart();
        }
        RefreshDocTabs();
        SaveSession();
        AppLog.Info(doc.Ed.File is { Length: > 0 } file ? $"Detached drawing: {file}" : $"Detached drawing: {doc.Name}");
        target.AdoptDetachedDoc(doc);
    }

    /// <summary>
    /// Opens a workspace module that keeps no per-window documents (ERP, MAIL, REMOTE)
    /// in a window of its own. When the module is the one on screen here, this window
    /// falls back to the 2D workspace.
    /// </summary>
    void ITitleHost.OpenModuleInNewWindow(ModuleKind kind, Point? screenPoint)
    {
        if (kind is not (ModuleKind.Erp or ModuleKind.Mail or ModuleKind.Remote)) return;
        if (AppWindows.Current is not { } windows) return;
        try
        {
            windows.OpenDetachedWindow(screenPoint, this, kind);
        }
        catch (Exception ex)
        {
            AppLog.Error("Could not open a new window for the detached module.", ex);
            ShowToast("Could not open a new window.", error: true);
            return;
        }
        if (ActiveModule == kind) LeaveOtherModes();
        AppLog.Info($"Detached module: {kind}");
    }

    private void AdoptDetachedDoc(Doc doc)
    {
        doc.Watch = doc.Drawing.On(change => OnChange(doc, change));
        doc.AutosaveRun = null;
        doc.AutosaveNext = null;
        doc.Recorded = false;
        doc.RecModified = null;
        _docs.Add(doc);
        _idleDocs.Track(doc);
        Activate(doc, fresh: true);
        SaveSession();
    }

    // Dock (IDockHost) -------------------------------------------------------

    public Control? PaletteControl(string id) => id switch
    {
        "properties" => _propsPalette,
        "layers" => _layerManager,
        "blocks" => _blockLib,
        _ => null,
    };

    public string PaletteTitle(string id) => id switch
    {
        "properties" => "Properties",
        "layers" => "Layers",
        "blocks" => "Blocks",
        _ => id,
    };

    public bool PaletteWide(string id) => id == "layers";

    public void DockPanelsChanged()
    {
        ArrangeChrome();
        SaveDockState(saveWidth: false);
    }

    public void DockResized() => SaveDockState(saveWidth: true);

    private static readonly string[] KnownPalettes = ["properties", "layers", "blocks"];

    private void RestoreDock()
    {
        var saved = AppStore.LoadDock();
        // Only palettes this version has: a stored name it does not know
        // would leave the dock showing nothing.
        var open = saved.Open.Where(id => KnownPalettes.Contains(id)).ToList();
        if (saved.Width > 0) _dock.Width = (int)(saved.Width * ChromeStyle.Scale(this));
        // The other palettes stay open (their tabs show) but only the active
        // one is displayed, like the reference's boot.
        _dock.SeedOpen(open);
        if (saved.Active != null && open.Contains(saved.Active) && Width / ChromeStyle.Scale(this) >= 1024)
            WhenSized(() => ShowDock(saved.Active));
    }

    private void SaveDockState(bool saveWidth)
    {
        // The width is written when a resize ends, like the reference; opening
        // or closing palettes keeps the stored width untouched.
        var saved = saveWidth ? null : AppStore.LoadDock();
        AppStore.SaveDock(new DockState
        {
            Open = [.. _dock.OpenIds],
            Active = _dock.ActiveId,
            Width = saveWidth ? (int)Math.Round(_dock.Width / ChromeStyle.Scale(this)) : saved!.Width,
        });
    }

    private void TogglePanel(string id)
    {
        if (_dock.ActiveId == id && _dock.Visible) _dock.Close(id);
        else ShowDock(id);
    }

    private void ShowDock(string id)
    {
        _dock.Open(id);
        if (id == "properties") _propsPalette.RefreshPanel(force: true);
        else if (id == "layers") _layerManager.RefreshPanel(force: true);
        else if (id == "blocks") _blockLib.RefreshPanel(force: true);
    }

    private void RefreshPanels(bool force)
    {
        if (!_dock.Visible) return;
        if (_dock.ActiveId == "properties") _propsPalette.RefreshPanel(force);
        else if (_dock.ActiveId == "layers") _layerManager.RefreshPanel(force);
        else if (_dock.ActiveId == "blocks") _blockLib.RefreshPanel(force);
    }

    internal void ViewMoved()
    {
        if (_doc != null) _doc.View = (_cam.Cx, _cam.Cy, _cam.Scale);
        _viewTimer.Stop();
        _viewTimer.Start();
    }

    // View nav (IViewNavHost) ------------------------------------------------

    public void Pan() => RunNamedCommand("PAN");
    public void ZoomExtents() => _editor.ZoomExtents();
    public void ZoomWindow() => RunNamedCommand("ZOOM", new CmdMisc.ZoomArgs { Mode = "window" });
    public void ZoomIn() => _editor.ZoomBy(1.6);
    public void ZoomOut() => _editor.ZoomBy(1 / 1.6);

    // IPropertiesHost --------------------------------------------------------

    IReadOnlySet<int> IPropertiesHost.Selection => _editor.Selection;

    (double Cx, double Cy, double Width, double Height, double Scale) IPropertiesHost.View =>
        (_cam.Cx, _cam.Cy, _cam.Width, _cam.Height, _cam.Scale);

    // History and views ------------------------------------------------------

    internal void Undo()
    {
        var d = _doc?.Drawing;
        if (d == null) return;
        var label = d.Undo();
        if (label == null)
        {
            _cmdLine.Log("Nothing to undo.", "muted");
            return;
        }
        AfterHistory();
        _cmdLine.Log(Loc.F("Undo: {0}", Loc.T(label)), "muted");
    }

    internal void Redo()
    {
        var d = _doc?.Drawing;
        if (d == null) return;
        var label = d.Redo();
        if (label == null)
        {
            _cmdLine.Log("Nothing to redo.", "muted");
            return;
        }
        AfterHistory();
        _cmdLine.Log(Loc.F("Redo: {0}", Loc.T(label)), "muted");
    }

    private void AfterHistory()
    {
        var d = _doc?.Drawing;
        if (d == null) return;
        var alive = _editor.Selection.Where(id => d.Entities.Contains(id)).ToList();
        _editor.SetSelection(alive);
        _editor.DrawOverlay();
        _canvas.Invalidate();
        UpdateTitle();
        _title.Invalidate();
        RefreshDocTabs();
        RefreshPanels(force: false);
    }

    internal void PushView()
    {
        _viewStack.Add((_cam.Cx, _cam.Cy, _cam.Scale));
        if (_viewStack.Count > 64) _viewStack.RemoveAt(0);
    }

    internal void ZoomPrevious()
    {
        if (_viewStack.Count == 0)
        {
            _cmdLine.Log("No previous view.", "muted");
            return;
        }
        var (cx, cy, scale) = _viewStack[^1];
        _viewStack.RemoveAt(_viewStack.Count - 1);
        _cam.SetState(cx, cy, scale);
        _editor.ViewChanged();
    }

    private void RunRegisteredCommand(string name) => _ = _editor.RunAsync(name);

    internal void CommandChanged(CommandDef? def)
    {
        _status.RefreshState();
        _ribbon.RefreshState();
        if (def == null && _doc != null)
        {
            UpdateTitle();
            RefreshDocTabs();
        }
    }

    internal void SelectionChanged()
    {
        _ribbon.RefreshState();
        _status.RefreshState();
        RefreshPanels(force: false);
    }

    // In-place text editing --------------------------------------------------

    internal bool FinishTextEditor()
    {
        if (_textEditor == null) return false;
        FinishText(commit: true);
        return true;
    }

    private void FinishText(bool commit)
    {
        var text = _textEditor;
        if (text == null || _finishingText) return;
        _finishingText = true;
        var value = text.Text;
        _textEditor = null;
        _canvas.Controls.Remove(text);
        text.Dispose();
        _finishingText = false;
        var tcs = _textTcs;
        _textTcs = null;
        tcs?.TrySetResult(commit ? value : null);
        _canvas.Focus();
        _canvas.Invalidate();
    }

    internal Task<string?> EditText(TextEditOptions opts)
    {
        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var s = ChromeStyle.Scale(_canvas);
        var anchor = _cam.ToScreen(opts.Anchor.X, opts.Anchor.Y);
        var text = new TextBox
        {
            Text = opts.Initial,
            Multiline = opts.Multiline,
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = Color.FromArgb(250, 250, 250),
            Font = ChromeStyle.Ui((float)Math.Clamp(opts.Height * _cam.Scale * s, 10.67f, 64f)),
            Location = new Point((int)(anchor.X * s), (int)(anchor.Y * s)),
            Width = Math.Max((int)(120 * s),
                opts.Multiline && opts.Width > 0 ? (int)(opts.Width * _cam.Scale * s) : (int)(260 * s)),
            Height = opts.Multiline
                ? Math.Max((int)(60 * s), (int)(opts.Height * _cam.Scale * s * 3.2))
                : (int)(26 * s),
        };
        _textEditor = text;
        _textTcs = tcs;
        text.TextChanged += (_, _) => opts.OnChange?.Invoke(text.Text);
        text.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter && (!opts.Multiline || e.Control))
            {
                e.SuppressKeyPress = true;
                FinishText(commit: true);
            }
            else if (e.KeyCode == Keys.Escape)
            {
                e.SuppressKeyPress = true;
                FinishText(commit: false);
            }
        };
        text.LostFocus += (_, _) =>
        {
            if (_textEditor == text && !_finishingText) FinishText(commit: true);
        };
        _canvas.Controls.Add(text);
        text.BringToFront();
        text.Focus();
        text.SelectAll();
        return tcs.Task;
    }

    internal void EditEntity(int id)
    {
        var e = _doc?.Drawing.Get(id);
        if (e == null) return;
        if (e is TextEntity or MTextEntity or LeaderEntity)
        {
            _ = EditTextInPlace(id, e);
            return;
        }
        _editor.SetSelection([id]);
        ShowDock("properties");
    }

    /// <summary>The reference editEntity's TEXTEDIT: edit the text where it sits.</summary>
    private async Task EditTextInPlace(int id, Entity e)
    {
        _editor.ClearSelection();
        _renderer.SetHidden(new HashSet<int> { id });
        var (ax, ay) = e switch
        {
            LeaderEntity l when l.Pts.Count >= 2 => (l.Pts[^2], l.Pts[^1]),
            TextEntity t => (t.X, t.Y),
            MTextEntity m => (m.X, m.Y),
            _ => (0.0, 0.0),
        };
        var opts = new TextEditOptions
        {
            Anchor = new Pt(ax, ay),
            Height = e switch
            {
                TextEntity t => t.H,
                MTextEntity m => m.H,
                LeaderEntity l => l.H,
                _ => 2.5,
            },
            Rot = e is TextEntity t2 ? t2.Rot : e is MTextEntity m2 ? m2.Rot : 0,
            Multiline = e is MTextEntity,
            Width = e is MTextEntity mt ? mt.Width : 0,
            Initial = EntityText(e) ?? "",
            OnChange = val =>
            {
                var copy = e.Clone();
                SetEntityText(copy, val);
                _renderer.SetPreview([copy], null);
            },
        };
        var v = await _ui.EditText(opts);
        _renderer.SetHidden(null);
        _renderer.SetPreview(null);
        var d = _doc?.Drawing;
        if (v != null && v != EntityText(e) && d != null)
        {
            d.Transaction("Edit text", () =>
            {
                var cur = d.Get(id);
                if (cur == null) return;
                if (v.Length == 0)
                {
                    d.Remove(id);
                    return;
                }
                var next = cur.Clone();
                SetEntityText(next, v);
                d.Replace(id, next);
            });
        }
        _canvas.Focus();
    }

    private static string? EntityText(Entity e) => e switch
    {
        TextEntity t => t.Value,
        MTextEntity m => m.Value,
        LeaderEntity l => l.Text,
        _ => null,
    };

    private static void SetEntityText(Entity e, string v)
    {
        switch (e)
        {
            case TextEntity t:
                t.Value = v;
                break;
            case MTextEntity m:
                m.Value = v;
                break;
            case LeaderEntity l:
                l.Text = v;
                break;
        }
    }

    // Context menu -----------------------------------------------------------

    internal void ShowContextMenu(double x, double y, IReadOnlyList<MenuEntry>? items)
    {
        if (items == null)
        {
            items =
            [
                new() { Label = "Undo", Shortcut = _shortcuts[ModuleKind.TwoD][ModuleShortcutAction.Undo].Format(), Action = Undo },
                new() { Label = "Redo", Shortcut = _shortcuts[ModuleKind.TwoD][ModuleShortcutAction.Redo].Format(), Action = Redo },
                MenuEntry.Sep(),
                new() { Label = "Zoom extents", Action = () => _editor.ZoomExtents() },
                new() { Label = "Select all", Action = () => _editor.SetSelection(_editor.AllEditable()) },
            ];
        }
        var menu = new List<MenuItem>();
        void Add(IEnumerable<MenuEntry> entries, List<MenuItem> into)
        {
            foreach (var e in entries)
            {
                if (e.Separator)
                {
                    into.Add(new MenuItem { Separator = true });
                    continue;
                }
                var mi = new MenuItem
                {
                    Label = e.Label ?? "",
                    Icon = MenuIcon.FromName(e.Icon),
                    Shortcut = e.Shortcut,
                    Action = e.Action,
                };
                if (e.Submenu is { Count: > 0 })
                {
                    mi.Submenu = new List<MenuItem>();
                    Add(e.Submenu, mi.Submenu);
                }
                into.Add(mi);
            }
        }
        Add(items, menu);
        var p = _canvas.PointToScreen(new Point((int)x, (int)y));
        MenuPopup.ShowMenu(this, menu, new Rectangle(p.X, p.Y, 0, 0));
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        ThemeManager.Changed -= ApplyTheme;
        AppModules.Changed -= OnModulesChanged;
        LeaveSession();
        _idleDocs.Dispose();
        foreach (var d in _docs) d.Watch.Dispose();
        _refreshTimer.Dispose();
        _viewTimer.Dispose();
        _toastTimer.Dispose();
        _surface?.Dispose();
        _bitmap = null;
        _propsPalette.Dispose();
        _layerManager.Dispose();
        _blockLib.Dispose();
        base.OnFormClosed(e);
    }

    // Nested helpers ---------------------------------------------------------

    private sealed class CadCanvas : Control
    {
        private readonly MainForm _f;

        public CadCanvas(MainForm f)
        {
            _f = f;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true;
            BackColor = ThemeManager.Active.BgCanvas;
        }

        private PointF Css(MouseEventArgs e)
        {
            var s = ChromeStyle.Scale(this);
            return new PointF(e.X / s, e.Y / s);
        }

        protected override void OnPaint(PaintEventArgs e) => _f.PaintCanvas(e.Graphics, ClientSize);

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            if (e.Button == MouseButtons.Left && _f.CmdLineDown(Css(e))) return;
            if (_f.NoDocument)
            {
                if (e.Button == MouseButtons.Left) _f.StartScreenClick(Css(e));
                return;
            }
            var info = ToInfo(e, e.Button);
            _f.PointerDown(info);
            if (e.Clicks == 2) _f.PointerDoubleClick(info);
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            var css = Css(e);
            if (_f.PanningActive)
            {
                Cursor = Cursors.Hand;
                _f.PointerMove(ToInfo(e, MouseButtons.None));
                return;
            }
            _f.CmdLineOver(css);
            Cursor = Cursors.Cross;
            _f.PointerMove(ToInfo(e, MouseButtons.None));
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (_f.TakeCmdLineDown()) return;
            if (e.Button == MouseButtons.Right)
            {
                if (!_f.NoDocument) _f.ContextMenuAt(Css(e));
            }
            else if (!_f.NoDocument)
            {
                _f.PointerUp(ToInfo(e, e.Button));
            }
            base.OnMouseUp(e);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (_f.CmdLineWheel(e.Delta)) return;
            var info = ToInfo(e, MouseButtons.None);
            info.DeltaY = e.Delta;
            _f.WheelAt(info);
            base.OnMouseWheel(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _f.PointerLeave();
            base.OnMouseLeave(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            _f.CanvasKeyDown(e);
            if (!e.SuppressKeyPress) base.OnKeyDown(e);
        }

        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            _f.CanvasKeyPress(e);
            if (!e.Handled) base.OnKeyPress(e);
        }

        private PointerInfo ToInfo(MouseEventArgs e, MouseButtons button)
        {
            var s = ChromeStyle.Scale(this);
            return new PointerInfo
            {
                PointerId = 1,
                PointerType = "mouse",
                Button = button switch
                {
                    MouseButtons.Left => 0,
                    MouseButtons.Middle => 1,
                    MouseButtons.Right => 2,
                    _ => -1,
                },
                ShiftKey = ModifierKeys.HasFlag(Keys.Shift),
                CtrlKey = ModifierKeys.HasFlag(Keys.Control),
                Sx = e.X / s,
                Sy = e.Y / s,
            };
        }
    }

    private sealed class CanvasRenderer : EditorRenderer
    {
        private readonly MainForm _f;
        public HashSet<int> Selection = new();
        public List<Entity> Preview = new();
        public Matrix2D? PreviewMatrix;
        public Matrix2D? DragMatrix;
        public HashSet<int>? Hidden;
        public int? Hover;

        public CanvasRenderer(MainForm f) => _f = f;

        public override void SetSelection(IReadOnlySet<int> ids)
        {
            Selection = new HashSet<int>(ids);
            _f.InvalidateCanvas();
        }

        public override void SetPreview(IReadOnlyList<Entity>? entities, Matrix2D? matrix = null)
        {
            Preview = entities != null ? new List<Entity>(entities) : new List<Entity>();
            PreviewMatrix = matrix;
            _f.InvalidateCanvas();
        }

        public override void SetDragMatrix(Matrix2D? matrix)
        {
            DragMatrix = matrix;
            _f.InvalidateCanvas();
        }

        public override void SetHidden(IReadOnlySet<int>? ids)
        {
            Hidden = ids != null ? new HashSet<int>(ids) : null;
            _f.InvalidateCanvas();
        }

        public override void SetHover(int? id)
        {
            Hover = id;
            _f.InvalidateCanvas();
        }

        public override void RebuildAll() => _f.InvalidateCanvas();

        public override void Invalidate() => _f.InvalidateCanvas();
    }

    private sealed class ShellUi : EditorUi
    {
        private readonly MainForm _f;
        public ShellUi(MainForm f) => _f = f;

        public override void Prompt(string? text, IReadOnlyList<PromptOption>? options = null, string? defaultLabel = null)
            => _f._cmdLine.Prompt(text, options, defaultLabel);

        public override void Log(string text, string kind = "info") => _f._cmdLine.Log(text, kind);

        public override void Coords(double x, double y, Pt? basePoint = null) => _f._status.SetCoords(x, y, basePoint);

        public override string Input() => _f._cmdLine.Input.Text;

        public override void SetInput(string text)
        {
            _f._cmdLine.Input.Text = text;
            _f._cmdLine.Input.SelectionStart = text.Length;
        }

        public override void Status() => _f._status.RefreshState();

        public override void ContextMenu(double x, double y, IReadOnlyList<MenuEntry>? items) =>
            _f.ShowContextMenu(x, y, items);

        public override void Toast(string message) => _f.ShowToast(message, error: false);

        public override void ViewChanged()
        {
            _f.InvalidateCanvas();
            _f.ViewMoved();
        }

        public override void CommandChanged(CommandDef? def) => _f.CommandChanged(def);

        public override void SelectionChanged() => _f.SelectionChanged();

        public override void EditEntity(int id) => _f.EditEntity(id);

        public override bool FinishTextEditor() => _f.FinishTextEditor();

        public override Task<string?> EditText(TextEditOptions opts) => _f.EditText(opts);

        public override Task<string?>? ChooseBlock() =>
            Task.FromResult<string?>(_f._doc == null ? null : BlockLibraryControl.Choose(_f, _f._doc.Drawing));

        public override void ShowHatchPanel(HatchSettings? settings, Action? refreshPreview) =>
            _f._ribbon.ShowHatchPanel(settings, refreshPreview);

        public override (double Left, double Top, double Right, double Bottom)? ViewInsets()
        {
            // The floating command line and the view nav sit over the drawing;
            // zoom extents keeps clear of them (CSS pixels, like the reference).
            var bottom = _f.Ed.Settings.ShowCmdLine ? 50.0 : 0.0;
            var right = _f._nav.Width / ChromeStyle.Scale(_f._nav) + 12.0;
            return (0, 0, right, bottom);
        }

        public override double UcsLift()
        {
            if (!_f.Ed.Settings.ShowCmdLine) return 0;
            var w = _f._canvas.ClientSize.Width / ChromeStyle.Scale(_f._canvas);
            var lineW = Math.Min(880, w - 140);
            var lineLeft = (w - lineW) / 2;
            return lineLeft <= 80 ? 108 : 0;
        }

        public override void Panning(bool on)
        {
            _f._panning = on;
            _f._canvas.Cursor = on ? Cursors.Hand : Cursors.Cross;
        }

        public override void Post(Action action)
        {
            if (_f.IsHandleCreated) _f.BeginInvoke(() =>
            {
                action();
                _f.InvalidateCanvas();
            });
            else action();
        }
    }

    private sealed class ShellApp : EditorApp
    {
        private readonly MainForm _f;
        public ShellApp(MainForm f) => _f = f;

        public override void PushView() => _f.PushView();
        public override void ZoomPrevious() => _f.ZoomPrevious();
        public override void Undo() => _f.Undo();
        public override void Redo() => _f.Redo();
        public override Task RunAppCommand(string method, object? args) => _f.RunAppCommand(method, args);

        public override void CopyToSystemClipboard(ClipboardData data)
        {
            try
            {
                System.Windows.Forms.Clipboard.SetText(ClipboardJson.Encode(data));
            }
            catch (Exception ex)
            {
                AppLog.Warn("System clipboard write failed; in-app clipboard remains active.", ex);
            }
        }

        public override ClipboardData? ReadSystemClipboard()
        {
            try
            {
                return System.Windows.Forms.Clipboard.ContainsText()
                    ? ClipboardJson.Decode(System.Windows.Forms.Clipboard.GetText())
                    : null;
            }
            catch (Exception ex)
            {
                AppLog.Warn("System clipboard text could not be decoded.", ex);
                return null;
            }
        }
    }
}
