// The 3D workspace: the desktop port of the part-modeling window
// (app.ts / shell.ts / fileops.ts): PropertyManager pane,
// viewport HUD, toasts, status bar and file operations.

using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BkCad.App.Chrome;
using BkCad.App.Translate;
using BkCad.Editor;
using BkCad.ThreeD;
using BkCad.ThreeD.App;
using BkCad.ThreeD.Formats.Sldprt;
using BkCad.ThreeD.Formats.Stl;
using BkCad.ThreeD.Kernel;
using BkCad.ThreeD.Model;
using BkCad.ThreeD.Platform;
using BkCad.ThreeD.Render;
using MenuItem = BkCad.App.Chrome.MenuItem;
using Sh = OCC.Core.TopoDS.TopoDS_Shape;

namespace BkCad.App.ThreeD;

internal sealed partial class ThreeDWorkspace : Control
{
    private const float StatusH = 26f;
    private const float LeftMin = 200f;
    private const float LeftMax = 520f;

    private static readonly JsonSerializerOptions CamelJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private static readonly string[] DisplayStyleOrder =
    {
        DisplayStyles.ShadedEdges, DisplayStyles.Shaded, DisplayStyles.HiddenRemoved,
        DisplayStyles.HiddenVisible, DisplayStyles.Wireframe,
    };

    private readonly MainForm _host;
    private readonly ThreeDViewport _viewport;
    private readonly StartCardControl _start;
    private Settings _settings = AppSettings.Default;
    private Dictionary<ModuleShortcutAction, HotkeyGesture> _shortcuts = null!;
    private bool _activated;
    private bool _loading;
    private CancellationTokenSource? _openRequest;
    private CancellationTokenSource? _importRequest;
    private CancellationTokenSource? _buildRequest;
    private Stopwatch? _rebuildWatch;
    private string _rebuildBase = "";
    private readonly System.Windows.Forms.Timer _rebuildClock = new() { Interval = 250 };
    private float _leftW = 280f;
    private string _hoverTag = "";
    private bool _splitDrag;
    private readonly System.Windows.Forms.Timer _statusTimer = new() { Interval = 5000 };
    private bool _rebuildBusy;
    private TaskCompletionSource<bool>? _rebuildIdle;
    private readonly System.Windows.Forms.Timer _coarseWait = new() { Interval = 16 };
    private RectangleF _unitsRect, _rebuildRect;

    public ThreeDWorkspace(MainForm host)
    {
        _host = host;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = false;
        BackColor = ThreeDTheme.Color("--viewport");
        _shortcuts = AppStore.LoadModuleShortcuts()[ModuleKind.ThreeD];

        _active = CreateWindow();
        _windows.Add(_active);
        _idleTabs = new IdleTabCloser<PartWindow>(
            () => _idleTabMinutes,
            w => ReferenceEquals(w, _active),
            w => _activated && !w.Session.Dirty && w.Panel == null,
            w => CloseWindow(w));
        _idleTabs.Track(_active);
        _viewport = new ThreeDViewport(_session)
        {
            PaintOverlay = PaintViewportOverlay,
            OverlayDown = OverlayDownHandler,
            OverlayMove = OverlayMoveHandler,
            OverlayUp = OverlayUpHandler,
            OverlayLeave = OverlayLeaveHandler,
        };
        _viewport.Clicked += (item, ev) => OnViewportClick(item, ev.Shift, ev.Ctrl);
        _viewport.ContextRequested += (item, screen, _) => OnViewportContextMenu(item, screen);
        _viewport.ContextChanged += OnSelectionChange;
        _viewport.CameraMoved += CheckAdaptiveMesh;
        _viewport.GotFocus += (_, _) => _ribbon?.ClearTabFocus();

        _start = new StartCardControl(this) { Visible = false };
        _ribbon = CreateRibbon();
        _winBar = new WindowTabBar(this) { Visible = false, Module = ModuleKind.ThreeD };
        Controls.Add(_viewport);
        Controls.Add(_start);
        Controls.Add(_ribbon);
        Controls.Add(_winBar);

        WirePanelHooks();
        WireAssemblyHooks();
        _statusTimer.Tick += (_, _) =>
        {
            _statusTimer.Stop();
            _statusText = DefaultStatus();
            Invalidate();
        };
        // A timer, not BeginInvoke: posted callbacks run before the pending paint,
        // and the whole point of the coarse pass is that it gets drawn first.
        _coarseWait.Tick += (_, _) =>
        {
            _coarseWait.Stop();
            var target = _coarseWaitWin;
            _coarseWaitWin = null;
            if (target != null && ReferenceEquals(target, _active)) RebuildNow();
        };
        _toastTimer.Tick += (_, _) => TickToasts();
        _rebuildClock.Tick += (_, _) => TickRebuildClock();
        Resize += (_, _) => ArrangeChildren();
    }

    /// <summary>First entry into parametric mode: desktop seams, settings, commands and the start screen.</summary>
    internal void Activate()
    {
        if (_activated) { SyncChrome(); return; }
        ThreeDDesktop.Install();
        LoadSettings();
        RegisterCommands();
        _commands.Changed += OnCommandsChanged;
        Loc.Changed += OnLanguageChanged;
        _activated = true;
        ThreeDTheme.SyncChoice(_host.ThemePreference);
        ApplySettingsToViewport();
        _viewport.ApplyTheme();
        ApplyTextBoxColors();
        NewDocument("Part1");
        _start.ShowCard();
        if (_ribbon != null) _ribbon.Visible = true;
        SyncChrome();
        ArrangeChildren();
        Invalidate();
    }

    private void LoadSettings()
    {
        _settings = LoadStoredSettings();
        _session.Settings = _settings;
    }

    /// <summary>Reads the saved 3D settings from the local store (defaults when missing or damaged).</summary>
    internal static Settings LoadStoredSettings()
    {
        try
        {
            var text = Files.LocalStorage?.GetItem("3d:settings") ?? Files.LocalStorage?.GetItem("threed:settings");
            if (!string.IsNullOrEmpty(text))
                return AppSettings.NormalizeSettings(JsonNode.Parse(text), AppSettings.Default);
        }
        catch (Exception e)
        {
            AppLog.Warn("3D settings could not be read; defaults used.", e);
        }
        return AppSettings.Default;
    }

    private void SaveSettings() => SaveStoredSettings(_settings);

    internal static void SaveStoredSettings(Settings settings)
    {
        try
        {
            Files.StoreLocally("3d:settings", JsonSerializer.Serialize(settings, CamelJson));
        }
        catch (Exception e)
        {
            AppLog.Warn("3D settings could not be saved.", e);
        }
    }

    /// <summary>The live 3D settings, or the stored copy when the workspace has not been activated yet.</summary>
    internal Settings SettingsSnapshot => _settings;

    /// <summary>Applies settings edited in the Options dialog to the live viewport and saves them.</summary>
    internal void ApplyDialogSettings(Settings next)
    {
        ChangeSettings(_ => next);
        SaveSettings();
    }

    internal void ApplyShortcuts(IReadOnlyDictionary<ModuleShortcutAction, HotkeyGesture> shortcuts)
    {
        _shortcuts = ModuleShortcuts.Normalize(ModuleKind.ThreeD, shortcuts);
        if (!_activated) return;
        ApplyCommandShortcuts();
        _commands.NotifyChanged();
    }

    private void ApplySettingsToViewport()
    {
        _viewport.ShowPlanes = _settings.ShowPlanes;
        _viewport.ShowOrigin = _settings.ShowOrigin;
        _viewport.ShowPmi = _settings.ShowPmi;
        _viewport.InvertZoom = _settings.InvertZoom;
        _session.Settings = _settings;
    }

    /// <summary>app.changeSettings: normalize the patched settings, apply them; the caller saves.</summary>
    internal void ChangeSettings(Func<Settings, Settings> patch)
    {
        var quality = _settings.Quality;
        var next = patch(_settings);
        var node = JsonSerializer.SerializeToNode(next, CamelJson);
        _settings = AppSettings.NormalizeSettings(node, _settings);
        ApplySettingsToViewport();
        _viewport.RefreshStates();
        _viewport.Invalidate();
        _commands.NotifyChanged();
        if (_settings.Quality != quality)
        {
            foreach (var w in _windows)
            {
                ResetMeshDetail(w);
                if (!ReferenceEquals(w, _active))
                {
                    w.RebuildRequest++;
                    w.Stale = true;
                }
            }
            RebuildNow();
        }
        _start.Invalidate();
        Invalidate();
    }

    /// <summary>syncChrome: the title bar (and window title) follows the part name and its modified mark.</summary>
    internal void SyncChrome()
    {
        if (!_activated) return;
        _host.SetThreeDTitle(_session.DocName, _session.Dirty);
        _winBar?.Invalidate();
        Invalidate();
    }

    internal bool Ready => _activated;
    internal bool Dirty => _session.Dirty;
    internal bool HasLocation => _location != null;
    internal string DocName => _session.DocName;
    internal string? CurrentPath => _location is { IsFile: true } loc ? loc.Path : null;
    internal ThreeDCommandRegistry Commands => _commands;

    /// <summary>Hands focus back to the workspace after the title bar search closes.</summary>
    internal void ReturnFocusFromSearch()
    {
        if (!_activated) return;
        if (_start.Visible)
        {
            _start.Focus();
            return;
        }
        if (IsHandleCreated) _viewport.Focus();
    }

    internal void ShowInfoToast(string message) => AddToast("info", null, message, null, 2500);

    private void OnCommandsChanged()
    {
        SyncChrome();
        _ribbon?.RefreshState();
        _viewport.Invalidate();
        Invalidate();
    }

    private void OnLanguageChanged()
    {
        if (!_activated) return;
        _commands.Changed -= OnCommandsChanged;
        RegisterCommands();
        _commands.Changed += OnCommandsChanged;
        _viewport.AccessibleName = Loc.T("3D view");
        _start.AccessibleName = Loc.T("Start");
        if (_ribbon != null) _ribbon.AccessibleName = Loc.T("3D tools");
        if (_tree != null) _tree.AccessibleName = Loc.T("Assembly Nodes");
        if (_winBar != null) _winBar.AccessibleName = Loc.T("Part windows");
        ApplyTextBoxColors();
        var n = _session.Selection.Items.Count;
        _statusText = _panel != null ? _panel.Title
            : n == 1 ? Describe(_session.Selection.Items[0])
            : n > 1 ? Loc.F("{0} items selected", n)
            : "Ready";
        _hoverTag = "";
        if (_panel != null) RefreshPanel();
        _pm?.Relayout();
        _start.Invalidate();
        _tree?.Invalidate();
        _viewport.Invalidate();
        _ribbon?.RefreshState();
        SyncChrome();
        Invalidate();
    }

    internal void SyncThemeChoice(ThemeMode mode)
    {
        if (!_activated) return;
        ThreeDTheme.SyncChoice(mode);
        _viewport.ApplyTheme();
        ApplyTextBoxColors();
        _start?.Invalidate();
        _tree?.Invalidate();
        _ribbon?.Invalidate();
        _winBar?.Invalidate();
        Invalidate();
    }

    internal void OnAppThemeChanged()
    {
        if (!_activated) return;
        SyncThemeChoice(_host.ThemePreference);
    }

    /// <summary>platform setThemeChoice: stores the choice and keeps the app's own theme mode in step.</summary>
    private void SetThemeChoice(string choice)
    {
        Theme.SetThemeChoice(choice);
        var mode = choice == "light" ? ThemeMode.Light : choice == "dark" ? ThemeMode.Dark : ThemeMode.System;
        if (_host.ThemePreference != mode) _host.SetThemeMode(mode);
        else SyncThemeChoice(mode);
    }

    private void ApplyTextBoxColors()
    {
        _pm?.RefreshColors();
    }

    private static UnitSystem ParseUnits(string s) => s switch
    {
        "CGS" => UnitSystem.CGS,
        "MKS" => UnitSystem.MKS,
        "IPS" => UnitSystem.IPS,
        _ => UnitSystem.MMGS,
    };

    // ---- document lifecycle ----

    private void NewDocument(string? name = null)
    {
        CancelReadRequests();
        CancelBuildRequest();
        ExitModes();
        var doc = Document.NewDocument(name ?? "Part1", ParseUnits(_settings.DefaultUnits));
        ResetAssemblyState(_active, null);
        _active.Parent = null;
        _active.ParentLeafId = null;
        _location = null;
        _active.SourcePath = null;
        ResetMeshDetail(_active);
        _loading = true;
        try
        {
            _session.LoadDocument(doc);
        }
        finally
        {
            _loading = false;
        }
        _session.Selection.Clear();
        _session.FitPending = false;
        RebuildNow();
        var cam = _viewport.Camera;
        cam.StopAnimation();
        cam.SetState(cam.FitState(Vec3.Zero, 60));
        _viewport.SetView("trimetric", false, false);
        HideStartCard();
        LayoutTree();
        SyncChrome();
        Invalidate();
    }

    private void LoadPartDocument(PartDocument doc, PartLocation? loc, AssemblyModel? assembly = null, ComponentSource? component = null) =>
        LoadPartDocument(_active, doc, loc, assembly, component);

    private void LoadPartDocument(PartWindow win, PartDocument doc, PartLocation? loc, AssemblyModel? assembly = null,
        ComponentSource? component = null, string? sourcePath = null, string? preparedBlob = null, Sh? preparedShape = null, bool keepView = false,
        PmiModel? pmi = null, string? pmiFeatureId = null)
    {
        var active = ReferenceEquals(win, _active);
        if (active)
        {
            CancelReadRequests();
            CancelBuildRequest();
        }
        if (active) ExitModes(); else DisposePanel(win);
        ResetAssemblyState(win, assembly);
        win.Location = loc;
        win.SourcePath = sourcePath;
        ResetMeshDetail(win);
        // Worth a second build only for a single imported body, where tessellation is
        // the cost; a feature tree spends its time in booleans and an assembly in
        // naming each leaf's faces and edges, neither of which a quality level can
        // defer (an assembly's coarse pass measured slower than its normal one).
        // A component opened from an assembly already has its named mesh built.
        win.CoarseFirst = assembly == null && component == null && _settings.Quality > 0 && doc.Features.Any(f => f is ImportFeature);
        _loading = true;
        try
        {
            win.Session.LoadDocument(doc);
        }
        finally
        {
            _loading = false;
        }
        win.Session.Assembly = assembly;
        win.Session.AssemblyVisible = assembly == null ? null : leaf => !win.HiddenLeaves.Contains(leaf.Id);
        win.Session.Pmi = pmi;
        win.Session.PmiFeatureId = pmi == null ? null : pmiFeatureId;
        win.Session.Component = component;
        if (preparedBlob != null && preparedShape != null) win.Session.PrepareImport(preparedBlob, preparedShape);
        win.Session.Selection.Clear();
        win.Session.FitPending = !keepView;
        win.ShowStart = false;
        if (!active)
        {
            // Built when the window is first switched to (RebuildNow on restore).
            win.HasCamera = false;
            win.History = new List<CameraState>();
            win.RebuildRequest++;
            win.Stale = true;
            return;
        }
        var cam = _viewport.Camera;
        cam.StopAnimation();
        if (!keepView) cam.SetState(cam.State() with { Rot = Camera.Views[ViewNames.Trimetric] });
        RebuildNow();
        HideStartCard();
        LayoutTree();
        SyncChrome();
        Invalidate();
    }

    private void OnStoreChange(string reason)
    {
        if (reason == "load")
        {
            _documentVersion++;
            _openRequest?.Cancel();
            _importRequest?.Cancel();
            _buildRequest?.Cancel();
            ApplyModelColor();
            RefreshAll();
        }
        if (reason != "saved") _revision++;
        if (reason != "load" && _start.Visible) HideStartCard();
        if (ColorKeyOf(_session.Store.Doc) != _shownColor) ApplyModelColor();
        if (!_loading && !_closingPanel)
        {
            if (reason == "annotation") _viewport.RefreshOverlays();
            else RebuildNow();
        }
        SyncChrome();
        _commands.NotifyChanged();
    }

    internal bool AddMeasureAnnotation(MeasureAnnotation? annotation)
    {
        if (annotation is not { IsValid: true }) return false;
        var existing = _session.Store.Doc.MeasureAnnotations;
        if (existing is not null && existing.Any(x => x is not null && SameMeasureAnnotation(x, annotation))) return false;
        var copy = annotation.Clone();
        _session.Store.Change(Loc.T("Measure"), doc =>
        {
            doc.MeasureAnnotations ??= new();
            doc.MeasureAnnotations.Add(copy);
        }, reason: "annotation");
        return true;
    }

    private static bool SameMeasureAnnotation(MeasureAnnotation a, MeasureAnnotation b)
    {
        if (a.Kind != b.Kind) return false;
        var valueScale = 1 + Math.Max(Math.Abs(a.Value), Math.Abs(b.Value));
        if (Math.Abs(a.Value - b.Value) > 1e-6 * valueScale) return false;
        static double MaxAbs(Vec3 p) => Math.Max(Math.Abs(p.X), Math.Max(Math.Abs(p.Y), Math.Abs(p.Z)));
        static bool Near(Vec3 p, Vec3 q) => Vec.Dist(p, q) <= 1e-6 * (1 + Math.Max(MaxAbs(p), MaxAbs(q)));
        return (Near(a.A, b.A) && Near(a.B, b.B)) || (Near(a.A, b.B) && Near(a.B, b.A));
    }

    private void RefreshAll()
    {
        _viewport.ClearModel();
        ShowPmHost();
        SyncChrome();
        _commands.NotifyChanged();
        _viewport.RefreshStates();
    }

    /// <summary>Everything in the document that decides face colours, so a store change knows
    /// whether the view's colours need reapplying.</summary>
    internal static string ColorKeyOf(PartDocument doc)
    {
        var sb = new StringBuilder(doc.Color ?? "");
        sb.Append(doc.ColorOverride ? "|1" : "|0");
        if (doc.NodeColors is { Count: > 0 } nodes)
            foreach (var kv in nodes.OrderBy(kv => kv.Key, StringComparer.Ordinal))
                sb.Append('|').Append(kv.Key).Append('=').Append(kv.Value);
        return sb.ToString();
    }

    private void ApplyModelColor()
    {
        _shownColor = ColorKeyOf(_session.Store.Doc);
        _viewport.ApplyModelColor();
    }

    // ---- rebuild and status ----

    private void RebuildNow()
    {
        var win = _active;
        win.RebuildRequest++;
        win.Stale = true;
        if (_rebuildBusy)
        {
            _buildRequest?.Cancel();
            _rebuildBase = Loc.T("Rebuilding...");
            ShowRebuilding(win);
            return;
        }
        if (!IsHandleCreated)
        {
            var input = win.Session.CaptureBuild(AdaptiveQuality(win));
            BuildResult res;
            try
            {
                res = win.Session.RunBuild(input);
                win.Session.ApplyBuild(res);
            }
            catch (OutOfMemoryException e)
            {
                AppLog.Error("3D rebuild ran out of memory.", e);
                ShowOutOfMemory(win.Session.DocName);
                BlockFineMesh(win);
                win.Stale = false;
                _viewport.SetLoading(false);
                return;
            }
            catch (Exception e)
            {
                AppLog.Error("3D rebuild failed.", e);
                AddToast("error", "Rebuild failed", e.Message);
                BlockFineMesh(win);
                win.Stale = false;
                _viewport.SetLoading(false);
                return;
            }
            win.MeshQuality = input.Quality;
            win.Stale = false;
            AfterRebuild(win, res);
            _viewport.SetLoading(false);
            return;
        }
        _rebuildBusy = true;
        _rebuildIdle = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _rebuildBase = Loc.T("Rebuilding...");
        _rebuildWatch = Stopwatch.StartNew();
        _rebuildClock.Start();
        ShowRebuilding(win);
        // Starting on the next message lets several requests made in one UI
        // action (close a panel, then change the document) share one build.
        BeginInvoke(new Action(StartRebuildLoop));
    }

    private void StartRebuildLoop()
    {
        if (IsDisposed)
        {
            _rebuildBusy = false;
            _rebuildClock.Stop();
            var idle = _rebuildIdle;
            _rebuildIdle = null;
            idle?.TrySetResult(true);
            return;
        }
        _ = RebuildLoopAsync();
    }

    // One build runs at a time on the worker builder; a request that arrives while
    // it is running cancels that build and bumps the sequence, so its result is
    // discarded and the newest document state is built next.
    private async Task RebuildLoopAsync()
    {
        try
        {
            while (true)
            {
                if (IsDisposed) return;
                var win = _active;
                if (!win.Stale) break;
                var seq = win.RebuildRequest;
                var session = win.Session;
                var input = session.CaptureBuild(AdaptiveQuality(win));
                var shown = session.CaptureShown();
                var cts = new CancellationTokenSource();
                _buildRequest = cts;
                var token = cts.Token;
                _rebuildBase = Loc.T("Rebuilding...");
                _rebuildWatch = Stopwatch.StartNew();
                _rebuildClock.Start();
                ShowRebuilding(win);
                BuildResult? res = null;
                Exception? error = null;
                var canceled = false;
                BuildResult? pendingPreview = null;
                long firstPreviewAt = 0;
                void ShowPreview(object? sender, EventArgs args)
                {
                    var first = Volatile.Read(ref firstPreviewAt);
                    if (first == 0 || Stopwatch.GetElapsedTime(first).TotalMilliseconds < 100) return;
                    var preview = Interlocked.Exchange(ref pendingPreview, null);
                    if (preview != null) Present(preview);
                }
                void Present(BuildResult preview)
                {
                    if (IsDisposed || token.IsCancellationRequested || !ReferenceEquals(_buildRequest, cts) ||
                        !ReferenceEquals(win, _active) || seq != win.RebuildRequest) return;
                    if (_viewport.ShowingCache) return;
                    if (preview.DisplayOnly is { } display)
                    {
                        _viewport.ShowCache(display, keepView: true);
                        return;
                    }
                    session.ApplyPartial(preview);
                    _viewport.SyncModel(settleFit: false, isPartial: true);
                }
                // A fast merge finishes before the next tick and needs no intermediate GPU upload.
                _rebuildClock.Tick += ShowPreview;
                var lastProgress = 0L;
                _buildingWin = win;
                _buildingComponentSource = input.Component?.Source;
                try
                {
                    res = await Task.Run(() => session.RunBuild(input,
                        (done, total, name) =>
                        {
                            var now = Stopwatch.GetTimestamp();
                            if (done != total && lastProgress != 0 && Stopwatch.GetElapsedTime(lastProgress, now).TotalMilliseconds < 100) return;
                            lastProgress = now;
                            PostBuildProgress(win, seq, done, total, name);
                        },
                        partial =>
                        {
                            // Progress starts at the final merge. Earlier previews can be useful for seconds.
                            if (Volatile.Read(ref lastProgress) == 0 || partial.DisplayOnly != null)
                            {
                                Post(() => Present(partial));
                                return;
                            }
                            Interlocked.CompareExchange(ref firstPreviewAt, Stopwatch.GetTimestamp(), 0);
                            Interlocked.Exchange(ref pendingPreview, partial);
                        }, token), token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    canceled = true;
                }
                catch (Exception e)
                {
                    error = e;
                }
                finally
                {
                    _rebuildClock.Tick -= ShowPreview;
                    if (ReferenceEquals(_buildingWin, win)) _buildingWin = null;
                    _buildingComponentSource = null;
                    if (ReferenceEquals(_buildRequest, cts)) _buildRequest = null;
                    cts.Dispose();
                    FlushPendingReleases();
                }
                if (IsDisposed) return;
                if (win.Released) continue;
                if (!ReferenceEquals(win, _active) || seq != win.RebuildRequest) continue;
                if (canceled)
                {
                    win.Stale = _detaching.Contains(win);
                    session.RestoreShown(shown);
                    _viewport.SyncModel(settleFit: false);
                    _rebuildText = _rebuildLast;
                    _viewport.SetLoading(false);
                    Invalidate();
                    break;
                }
                if (res == null)
                {
                    if (error is OutOfMemoryException oom)
                    {
                        AppLog.Error("3D rebuild ran out of memory.", oom);
                        if (ReferenceEquals(win, _active)) ShowOutOfMemory(win.Session.DocName);
                    }
                    else if (error != null)
                    {
                        AppLog.Error("3D rebuild failed.", error);
                        if (ReferenceEquals(win, _active)) AddToast("error", "Rebuild failed", error.Message);
                    }
                    BlockFineMesh(win);
                    win.Stale = false;
                    session.RestoreShown(shown);
                    _viewport.SyncModel(settleFit: false);
                    _rebuildText = _rebuildLast;
                    Invalidate();
                    break;
                }
                win.MeshQuality = input.Quality;
                win.Stale = false;
                session.ApplyBuild(res);
                AfterRebuild(win, res);
                if (seq == win.RebuildRequest) break;
            }
        }
        catch (OutOfMemoryException e)
        {
            AppLog.Error("3D rebuild ran out of memory.", e);
            if (!IsDisposed)
            {
                ShowOutOfMemory(_active.Session.DocName);
                BlockFineMesh(_active);
                _active.Stale = false;
                _rebuildText = _rebuildLast;
                Invalidate();
            }
        }
        finally
        {
            _rebuildBusy = false;
            _buildRequest = null;
            _rebuildClock.Stop();
            FlushPendingReleases();
            var idle = _rebuildIdle;
            _rebuildIdle = null;
            idle?.TrySetResult(true);
            if (!IsDisposed) _viewport.SetLoading(_active.Stale);
        }
    }

    private string FormatRebuildText(string baseText)
    {
        var secs = _rebuildWatch != null ? (int)_rebuildWatch.Elapsed.TotalSeconds : 0;
        return secs >= 1 ? baseText + " · " + Loc.F("Elapsed {0} s", secs) : baseText;
    }

    private void TickRebuildClock()
    {
        if (IsDisposed || !_rebuildBusy) return;
        var text = FormatRebuildText(_rebuildBase);
        if (_rebuildText == text) return;
        _rebuildText = text;
        Invalidate();
    }

    private void ShowRebuilding(PartWindow win)
    {
        win.RebuildText = FormatRebuildText(_rebuildBase);
        if (ReferenceEquals(win, _active)) _viewport.SetLoading(true);
        Invalidate();
    }

    // Progress and partial results come from the worker building thread; both are
    // handed to the UI thread, which drops them once their request is no longer current.
    private void PostBuildProgress(PartWindow win, int seq, int done, int total, string name)
    {
        if (IsDisposed) return;
        Post(() =>
        {
            if (IsDisposed || !ReferenceEquals(win, _active) || seq != win.RebuildRequest) return;
            _rebuildBase = name.Length > 0 ? Loc.F("Rebuilding {0}/{1} · {2}", done, total, name) : Loc.F("Rebuilding {0}/{1}", done, total);
            _rebuildText = FormatRebuildText(_rebuildBase);
            Invalidate();
        });
    }

    private void Post(Action action)
    {
        try
        {
            BeginInvoke(action);
        }
        catch (Exception e) when (e is InvalidOperationException or ObjectDisposedException)
        {
        }
    }

    private void AfterRebuild(PartWindow win, BuildResult res)
    {
        var ms = (long)Math.Floor(res.Ms + 0.5);
        win.RebuildText = ms + " ms";
        win.RebuildLast = win.RebuildText;
        win.RebuildTitle = Loc.F("Rebuild took {0} ms ({0} ms including transfer)", ms);
        _viewport.SyncModel();
        win.Panel?.OnBuild(res);
        if (win.Panel != null) _viewport.RehoverSoon();
        var errors = win.Session.FailedStatuses();
        if (errors.Count > 0 && win.Panel == null)
            SetStatus(Loc.F("Rebuild error in {0}: {1}", win.Session.Store.Feature(errors[0].Id)?.Name ?? Loc.T("a feature"), ThreeDText.Error(errors[0].Error ?? "")), true);
        _commands.NotifyChanged();
        Invalidate();
        if (win.CoarseFirst)
        {
            // The coarse body is on screen now; build the level that was asked for.
            win.CoarseFirst = false;
            win.Stale = true;
            _coarseWaitWin = win;
            if (IsHandleCreated) _coarseWait.Start();
            else if (ReferenceEquals(win, _active)) RebuildNow();
            return;
        }
        CheckAdaptiveMesh();
    }

    // An opened file is meshed at the coarsest level first, so a body is on screen
    // while the level the user asked for is built behind it.
    private double? AdaptiveQuality(PartWindow win) => win.CoarseFirst ? 0 : win.FineMesh ? ModelBuilder.MaxQuality : null;

    private void ResetMeshDetail(PartWindow win)
    {
        win.FineMesh = false;
        win.FineBlocked = false;
        win.CoarseFirst = false;
        if (ReferenceEquals(_coarseWaitWin, win))
        {
            _coarseWaitWin = null;
            _coarseWait.Stop();
        }
        win.MeshQuality = double.NaN;
    }

    private void BlockFineMesh(PartWindow win)
    {
        win.CoarseFirst = false;
        if (ReferenceEquals(_coarseWaitWin, win))
        {
            _coarseWaitWin = null;
            _coarseWait.Stop();
        }
        if (!win.FineMesh) return;
        win.FineMesh = false;
        win.FineBlocked = true;
    }

    // Once the view is closer than the displayed mesh's chord tolerance, a fine
    // mesh is built in the background and swapped in when it arrives; the coarse
    // mesh stays on screen meanwhile. The fine quality sticks until the document
    // or the quality setting changes, so zooming in and out rebuilds once.
    private void CheckAdaptiveMesh()
    {
        var win = _active;
        var session = win.Session;
        if (session.MeshOnly) return;
        if (win.FineMesh || win.FineBlocked || session.Mesh is null || session.Bbox is not { } bbox) return;
        if (double.IsNaN(win.MeshQuality) || _viewport.Camera.Animating) return;
        var diag = Vec.Dist(bbox.Min, bbox.Max);
        if (!ModelBuilder.NeedsFinerMesh(_viewport.Camera.PixelSize, diag, win.MeshQuality)) return;
        win.FineMesh = true;
        RebuildNow();
    }

    internal void SetStatus(string text, bool flash = false)
    {
        _statusText = text;
        _statusTimer.Stop();
        if (flash) _statusTimer.Start();
        Invalidate();
    }

    private void ClearStatus(string? text = null)
    {
        if (text != null && _statusText != text) return;
        _statusTimer.Stop();
        _statusText = DefaultStatus();
        Invalidate();
    }

    private string DefaultStatus() => _panel != null ? _panel.Title : "Ready";

    private void OnSelectionChange()
    {
        _commands.NotifyChanged();
        if (_panel != null) return;
        var n = _session.Selection.Items.Count;
        if (n == 1) SetStatus(Describe(_session.Selection.Items[0]));
        else if (n > 1) SetStatus(Loc.F("{0} items selected", n));
        else SetStatus("Ready");
    }

    internal void FocusViewport()
    {
        if (_start.Visible) return;
        _ribbon?.ClearTabFocus();
        if (IsHandleCreated) _viewport.Focus();
    }

    // ---- layout ----

    private void ArrangeChildren()
    {
        var s = ChromeStyle.Scale(this);
        var w = ClientSize.Width;
        var h = ClientSize.Height;
        var statusPx = (int)Math.Ceiling(StatusH * s);
        var cmPx = (int)Math.Ceiling(RibbonHeightCss * s);
        var barPx = (int)Math.Ceiling(WindowBarHeightCss * s);
        if (_ribbon != null) _ribbon.SetBounds(0, 0, w, cmPx);
        if (_winBar != null) _winBar.SetBounds(0, cmPx, w, barPx);
        var top = cmPx + barPx;
        var vx = (int)Math.Round((_leftW + 2) * s);
        var vw = Math.Max(10, w - vx);
        var vh = Math.Max(10, h - statusPx - top);
        _viewport.SetBounds(vx, top, vw, vh);
        _start.SetBounds(vx, top, vw, vh);
        LayoutPm();
        LayoutTree();
    }

    // ---- painting ----

    protected override void OnPaint(PaintEventArgs e)
    {
        var s = ChromeStyle.BeginScale(e.Graphics, this);
        var g = e.Graphics;
        var w = Width / s;
        var h = Height / s;
        if (!_activated)
        {
            using var empty = new SolidBrush(ThreeDTheme.Color("--viewport"));
            g.FillRectangle(empty, 0, 0, w, h);
            return;
        }
        using (var bg = new SolidBrush(ThreeDTheme.Color("--viewport"))) g.FillRectangle(bg, 0, 0, w, h);
        var bodyH = h - StatusH;
        var cmH = RibbonHeightCss + WindowBarHeightCss;
        var paneH = Math.Max(1f, bodyH - cmH);
        var innerW = _leftW - 1;
        var saved = g.Save();
        g.TranslateTransform(0, cmH);
        using (var panel = new SolidBrush(ThreeDTheme.Color("--panel"))) g.FillRectangle(panel, 0, 0, _leftW, paneH);
        using (var pen = new Pen(ThreeDTheme.Color("--border")))
            g.DrawLine(pen, _leftW - 0.5f, 0, _leftW - 0.5f, paneH);
        if (_panel == null && _assembly == null && ParentWindow == null) PaintPm(g, innerW, paneH);
        if (_splitDrag || _hoverTag == "splitter")
        {
            using var hi = new SolidBrush(ThreeDTheme.Color("--accent-border"));
            g.FillRectangle(hi, _leftW - 3, 0, 5, paneH);
        }
        g.Restore(saved);
        PaintStatus(g, w, h, bodyH);
    }

    private void PaintPm(UiGraphics g, float innerW, float bodyH) =>
        PaintPaneHint(g, innerW, "Start a command to see its properties here.");

    private void PaintPaneHint(UiGraphics g, float innerW, string text)
    {
        var th = (float)Math.Ceiling(WrapHeight(g, text, ChromeStyle.Ui(12), innerW - 24 - 22));
        var r = new RectangleF(12, 12, innerW - 24, th + 18);
        ChromeStyle.Box(g, r, 5, ThreeDTheme.Color("--accent-weak"), ThreeDTheme.Color("--accent-border"));
        ChromeStyle.Text(g, text, ChromeStyle.Ui(12), ThreeDTheme.Color("--text"),
            new RectangleF(r.X + 11, r.Y + 9, r.Width - 22, r.Height - 18), StringAlignment.Near, wrap: true, ellipsis: false);
    }

    private static float WrapHeight(UiGraphics? g, string text, Font font, float width)
    {
        text = Loc.T(text);
        return (float)WpfText.WrappedHeight(text, font, Math.Max(1, Math.Floor(width)));
    }

    private void PaintStatus(UiGraphics g, float w, float h, float bodyH)
    {
        var dark = ThemeManager.Active.IsDark;
        var chrome = ModuleTheme.Surface(ThreeDTheme.Color("--chrome"), ModuleKind.ThreeD, dark, chrome: true);
        using (var bg = new SolidBrush(chrome)) g.FillRectangle(bg, 0, bodyH, w, StatusH);
        using (var pen = new Pen(ThreeDTheme.Color("--border")))
            g.DrawLine(pen, 0, bodyH + 0.5f, w, bodyH + 0.5f);
        var font = ChromeStyle.Ui(12);
        var cellY = bodyH + 4.5f;
        var units = _session.Store.Doc.Units.ToString();
        var uW = (float)Math.Ceiling(ChromeStyle.Measure(g, units, font).Width) + 20;
        _unitsRect = new RectangleF(w - 6 - uW, cellY, uW, 18);
        var rW = (float)Math.Ceiling(ChromeStyle.Measure(g, _rebuildText, font).Width) + 20;
        rW = Math.Min(rW, Math.Max(120, w * 0.5f));
        _rebuildRect = new RectangleF(_unitsRect.X - rW, cellY, rW, 18);

        ChromeStyle.Text(g, _statusText, font, ThreeDTheme.Color("--text-2"),
            new RectangleF(10, bodyH + 1, Math.Max(0, _rebuildRect.X - 14), 25));
        using (var pen = new Pen(ThreeDTheme.Color("--border")))
        {
            g.DrawLine(pen, _rebuildRect.X + 0.5f, cellY, _rebuildRect.X + 0.5f, cellY + 18);
            g.DrawLine(pen, _unitsRect.X + 0.5f, cellY, _unitsRect.X + 0.5f, cellY + 18);
        }
        ChromeStyle.Text(g, _rebuildText, font, ThreeDTheme.Color("--text-2"),
            new RectangleF(_rebuildRect.X + 10, cellY, _rebuildRect.Width - 20, 18));
        var uHover = _hoverTag == "units";
        if (uHover) ChromeStyle.Fill(g, _unitsRect, 3, ThreeDTheme.Color("--hover"));
        ChromeStyle.Text(g, units, font, ThreeDTheme.Color(uHover ? "--text" : "--text-2"),
            new RectangleF(_unitsRect.X + 10, cellY, _unitsRect.Width - 10, 18));
    }

    // ---- pointer handling on the pane chrome ----

    private PointF CssPoint(Point loc)
    {
        var s = ChromeStyle.Scale(this);
        return new PointF(loc.X / s, loc.Y / s);
    }

    private float BodyHeightCss => Height / ChromeStyle.Scale(this) - StatusH;

    private string CoreHit(PointF p)
    {
        var cmH = RibbonHeightCss + WindowBarHeightCss;
        if (p.Y >= BodyHeightCss) return _unitsRect.Contains(p) ? "units" : "";
        if (p.Y < cmH) return "";
        if (p.X >= _leftW - 3 && p.X < _leftW + 2 && p.Y < BodyHeightCss) return "splitter";
        return "";
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var p = CssPoint(e.Location);
        if (_splitDrag)
        {
            _leftW = Math.Clamp(p.X, LeftMin, LeftMax);
            ArrangeChildren();
            Invalidate();
            _viewport.Invalidate();
            return;
        }
        var cmH = RibbonHeightCss + WindowBarHeightCss;
        if (p.Y < cmH)
        {
            if (_hoverTag.Length > 0)
            {
                _hoverTag = "";
                Invalidate();
            }
            return;
        }
        var tag = CoreHit(p);
        if (tag != _hoverTag)
        {
            _hoverTag = tag;
            Invalidate();
        }
        Cursor = tag == "units" ? Cursors.Hand : tag == "splitter" ? Cursors.SizeWE : Cursors.Default;
        if (tag == "units") Tooltips.Hover(this, new TipSpec("Unit system"), PointToScreen(e.Location));
        else Tooltips.Hide();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoverTag.Length > 0)
        {
            _hoverTag = "";
            Invalidate();
        }
        Tooltips.Hide();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        Focus();
        var p = CssPoint(e.Location);
        _ribbon?.ClearTabFocus();
        var tag = CoreHit(p);
        if (tag == "splitter")
        {
            _splitDrag = true;
            Capture = true;
            Invalidate();
            return;
        }
        if (tag == "units")
        {
            OpenUnitsMenu();
            return;
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_splitDrag)
        {
            _splitDrag = false;
            Capture = false;
            Invalidate();
            return;
        }
    }

    private void ShowPmHost()
    {
        LayoutPm();
        LayoutTree();
        if (_panel != null) _pm.ShowPanel(_panel);
        Invalidate();
    }

    // ---- keyboard entry points (called by MainForm) ----

    internal bool HandleKey(Keys keyData)
    {
        if (!_activated) return false;
        var code = keyData & Keys.KeyCode;
        var ctrl = (keyData & Keys.Control) != 0;
        var alt = (keyData & Keys.Alt) != 0;
        var shift = (keyData & Keys.Shift) != 0;

        if (ctrl && !alt && code == Keys.K)
        {
            _host.FocusThreeDSearch();
            return true;
        }

        if (ctrl && !alt && code == Keys.Tab && _windows.Count > 1)
        {
            var index = _windows.IndexOf(_active);
            SwitchTo(_windows[(index + (shift ? -1 : 1) + _windows.Count) % _windows.Count]);
            return true;
        }

        if (_start.Visible && _start.Focused && _start.HandleKey(keyData)) return true;

        if (_pm.TextFocus)
        {
            if (ModuleShortcuts.Matches(_shortcuts, ModuleShortcutAction.Save, keyData))
            {
                _commands.Run("save");
                return true;
            }
            if (ModuleShortcuts.Matches(_shortcuts, ModuleShortcutAction.SaveAs, keyData))
            {
                _commands.Run("saveAs");
                return true;
            }
            if (_pm.HandleKey(keyData)) return true;
            // A number field passes on an Esc it had nothing to take back for.
            if (code != Keys.Escape) return false;
        }
        if (code == Keys.Escape && !ctrl && !alt)
        {
            MenuPopup.CloseAllMenus();
            Tooltips.Hide();
            if (_panel != null) { ClosePanel(false); return true; }
            if (_session.Selection.Items.Count > 0) _session.Selection.Clear();
            return true;
        }
        if (_ribbon?.TabFocusMode == true && !ctrl && !alt && code is Keys.Left or Keys.Right or Keys.Home or Keys.End)
        {
            _ribbon.CycleTab(code);
            return true;
        }
        if (_panel != null && _ribbon?.TabFocusMode != true && _pm.HandleHostKey(keyData)) return true;
        if (_panel != null && !ctrl && !alt && code == Keys.Return && _ribbon?.TabFocusMode != true)
        {
            ClosePanel(true);
            return true;
        }
        var cmd = _commands.Match(keyData);
        if (cmd != null && (!cmd.ReleaseShortcut || _commands.IsEnabled(cmd.Id)))
        {
            _commands.Run(cmd.Id);
            return true;
        }
        return false;
    }

    // ---- menus shared by the pane, the HUD and the viewport ----

    private void OpenUnitsMenu()
    {
        var items = Units.UNIT_SYSTEMS.Values.Select(u => new MenuItem
        {
            Label = u.Label,
            Radio = true,
            Checked = u.Id == _session.Store.Doc.Units,
            Action = () => SetPartUnits(u.Id),
        }).ToList();
        var s = ChromeStyle.Scale(this);
        var pt = PointToScreen(new Point((int)Math.Round(_unitsRect.X * s), (int)Math.Round(_unitsRect.Y * s)));
        Tooltips.Hide();
        MenuPopup.ShowMenu(_host, items, new Rectangle(pt.X, pt.Y, 0, 0), theme: ThreeDTheme.Ui());
    }

    private void ShowContextMenu(List<MenuItem> items, Point screenPx)
    {
        var s = ChromeStyle.Scale(_host);
        Tooltips.Hide();
        MenuPopup.ShowMenu(_host, items, new Rectangle(screenPx.X, screenPx.Y - (int)Math.Round(2 * s), 0, 0), theme: ThreeDTheme.Ui());
    }

    private static MenuItem Sep() => new() { Separator = true };

    private MenuItem CmdItem(string cid, string? labelOverride = null)
    {
        var c = _commands.Get(cid);
        return new MenuItem
        {
            Label = labelOverride ?? c?.Label ?? cid,
            Icon = c?.Icon == null ? null : MenuIcon.FromName(c.Icon),
            Shortcut = c?.Shortcut == null ? null : ThreeDCommandRegistry.FormatShortcut(c.Shortcut),
            Disabled = !_commands.IsEnabled(cid),
            Action = () => _commands.Run(cid),
        };
    }

    private List<MenuItem> ViewMenuItems()
    {
        var view = _viewport.Camera.ViewName() ?? "";
        MenuItem ViewItem(string cmd)
        {
            var it = CmdItem(cmd);
            var name = cmd == "normalTo" ? null : cmd[4..].ToLowerInvariant();
            if (name != null)
            {
                it.Checked = name == view;
                it.Radio = true;
            }
            return it;
        }
        return new List<MenuItem>
        {
            ViewItem("viewFront"), ViewItem("viewBack"), ViewItem("viewLeft"),
            ViewItem("viewRight"), ViewItem("viewTop"), ViewItem("viewBottom"),
            Sep(),
            ViewItem("viewIsometric"), ViewItem("viewTrimetric"), ViewItem("viewDimetric"),
            Sep(),
            ViewItem("normalTo"),
        };
    }

    private List<MenuItem> DisplayMenuItems()
    {
        return DisplayStyleOrder.Select(s =>
        {
            var it = CmdItem("style:" + s);
            it.Checked = _viewport.Renderer.DisplayStyle == s;
            it.Radio = true;
            return it;
        }).ToList();
    }

    private List<MenuItem> VisibilityMenuItems()
    {
        string[] ids = { "showPlanes", "showOrigin", "showPmi" };
        return ids.Select(id => new MenuItem
        {
            Label = _commands.Get(id)?.Label ?? id,
            Checked = _commands.IsChecked(id),
            Action = () => _commands.Run(id),
        }).ToList();
    }

    private void OpenViewMenu()
    {
        var s = ChromeStyle.Scale(_viewport);
        var wCss = _viewport.ClientSize.Width / s;
        var x = _vpMouse?.X ?? wCss / 2;
        var y = _vpMouse?.Y ?? 60;
        var pt = _viewport.PointToScreen(new Point((int)Math.Round(x * s), (int)Math.Round(y * s)));
        ShowContextMenu(ViewMenuItems(), pt);
    }

    private void OpenVisibilityMenu()
    {
        var s = ChromeStyle.Scale(_viewport);
        var wCss = _viewport.ClientSize.Width / s;
        LayoutHud(wCss);
        var x = _hudRect.Left + _hudRect.Width / 2;
        var y = _hudRect.Bottom + 4;
        var pt = _viewport.PointToScreen(new Point((int)Math.Round(x * s), (int)Math.Round(y * s)));
        ShowContextMenu(VisibilityMenuItems(), pt);
    }

    private void CycleDisplayStyle()
    {
        var i = Array.IndexOf(DisplayStyleOrder, _viewport.Renderer.DisplayStyle);
        _commands.Run("style:" + DisplayStyleOrder[(i + 1) % DisplayStyleOrder.Length]);
    }

    // ---- viewport events ----

    private void OnViewportClick(SelItem? item, bool shift, bool ctrl)
    {
        MenuPopup.CloseAllMenus();
        if (_panel != null)
        {
            if (item != null && _panel.OnPick(item, shift || ctrl))
            {
                _viewport.RefreshStates();
                return;
            }
            if (item == null) return;
        }
        if (item == null)
        {
            if (!shift && !ctrl)
            {
                _session.Selection.Clear();
                SyncTreeFromViewport(null, cleared: true);
            }
            return;
        }
        if (shift || ctrl) _session.Selection.Toggle(item);
        else _session.Selection.Set(new List<SelItem> { item });
        SyncTreeFromViewport(item, cleared: false);
    }

    private void OnViewportContextMenu(SelItem? item, Point screen)
    {
        var items = ContextItemsViewport("viewport");
        if (items.Count > 0) ShowContextMenu(items, screen);
    }

    private List<MenuItem> ContextItemsViewport(string target = "viewport")
    {
        var sel = _session.Selection.Items.Count > 0 ? _session.Selection.Items[0] : null;
        var items = new List<MenuItem>();
        if (sel != null)
        {
            var plane = SelectedPlaneRef();
            if (plane != null)
            {
                items.Add(CmdItem("normalTo"));
                items.Add(Sep());
            }
            if (sel.Kind == SelKinds.Face)
            {
                items.Add(CmdItem("measure"));
                items.Add(Sep());
            }
            if (sel.Kind == SelKinds.Edge)
            {
                items.Add(CmdItem("measure"));
                items.Add(Sep());
            }
        }
        items.Add(CmdItem("zoomFit"));
        items.Add(new MenuItem
        {
            Label = "View Orientation",
            Icon = MenuIcon.FromName(ThreeDIcon("viewOrientation")),
            Submenu = ViewMenuItems(),
        });
        items.Add(new MenuItem
        {
            Label = "Display Style",
            Icon = MenuIcon.FromName(ThreeDIcon("shadedEdges")),
            Submenu = DisplayMenuItems(),
        });
        if (target == "reference")
        {
            items.Insert(0, new MenuItem
            {
                Label = "Show/Hide Planes",
                Icon = MenuIcon.FromName(ThreeDIcon("plane")),
                Action = () => _commands.Run("showPlanes"),
            });
            items.Insert(1, Sep());
        }
        return items;
    }

    // ---- file operations (fileops.ts) ----

    private PartDocument? ParsePart(byte[] data)
    {
        try
        {
            return Document.ParsePart(data);
        }
        catch (OutOfMemoryException)
        {
            throw;
        }
        catch (Exception e)
        {
            AppLog.Error("Could not open 3D part.", e);
            AddToast("error", "Could not open the part", e.Message);
            return null;
        }
    }

    private CancellationToken BeginOpen()
    {
        _openRequest?.Cancel();
        _openRequest = new CancellationTokenSource();
        return _openRequest.Token;
    }

    private CancellationToken BeginImport()
    {
        _importRequest?.Cancel();
        _importRequest = new CancellationTokenSource();
        return _importRequest.Token;
    }

    private void CancelReadRequests(bool open = true, bool import = true)
    {
        if (open) _openRequest?.Cancel();
        if (import) _importRequest?.Cancel();
    }

    private void CancelBuildRequest() => _buildRequest?.Cancel();

    /// <summary>
    /// The file a STEP import may be read in place from, or null when it may not.
    /// Text that decodes without a replacement character and without a byte-order
    /// mark re-encodes to the file's own bytes, so the kernel sees the same file
    /// either way; otherwise the temp copy is what the document's text describes.
    /// </summary>
    private static string? DirectSource(string path, byte[] bytes, string text)
    {
        if (bytes.Length > 2 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) return null;
        if (text.IndexOf((char)0xFFFD) >= 0) return null;
        return Path.GetFullPath(path);
    }

    private static bool CanOpen(string name)
    {
        var low = name.ToLowerInvariant();
        return Files.IsPartFile(name) || low.EndsWith(".json", StringComparison.Ordinal)
            || Files.IsStepFile(name) || Files.IsIgesFile(name) || Files.IsSolidWorksFile(name)
            || Files.IsParasolidFile(name) || Files.IsStlFile(name);
    }

    private async Task OpenFromDeviceAsync(CancellationToken? signal = null)
    {
        var openSignal = signal ?? BeginOpen();
        using var dlg = new OpenFileDialog
        {
            Title = Loc.T("Open 3D file"),
            Filter = Loc.T("Parts and models|*.bk3d;*.json;*.step;*.stp;*.igs;*.iges;*.sldprt;*.x_t;*.stl|All files (*.*)|*.*"),
        };
        if (dlg.ShowDialog(_host) != DialogResult.OK) return;
        await OpenDevicePathAsync(dlg.FileName, openSignal);
    }

    internal Task OpenFileAsync(string path)
    {
        HideStartCard();
        return OpenDevicePathAsync(path, BeginOpen());
    }

    private async Task OpenDevicePathAsync(string path, CancellationToken openSignal)
    {
        var name = Path.GetFileName(path);
        if (!CanOpen(name))
        {
            AddToast("error", null,
                Loc.F("{0} is not a file 3D opens. Choose a part ({1}), a STEP file (.step, .stp), an IGES file (.igs, .iges), a SolidWorks part (.sldprt), a Parasolid text file (.x_t) or an STL file (.stl).", name, Files.EXT),
                null, 8000);
            return;
        }
        if (openSignal.IsCancellationRequested) return;
        if (FindFileWindow(path) is { } open)
        {
            SwitchTo(open);
            return;
        }
        double size;
        try
        {
            size = new FileInfo(path).Length;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"3D: file size could not be read for {path}.", ex);
            size = 0;
        }
        if (TooLarge(size)) return;
        if (MemoryTooSmall(size, name)) return;
        if (!ConfirmLargeFile(size, name) || openSignal.IsCancellationRequested) return;
        HideStartCard();
        AppLog.Info($"Opening 3D file: {path}");
        try
        {
            var sourcePath = Path.GetFullPath(path);
            if (Files.IsSolidWorksFile(name))
            {
                var data = await File.ReadAllBytesAsync(path, openSignal);
                if (!openSignal.IsCancellationRequested) await OpenSolidWorksAsync(data, name, openSignal, sourcePath);
                return;
            }
            if (Files.IsParasolidFile(name))
            {
                var data = await File.ReadAllBytesAsync(path, openSignal);
                if (!openSignal.IsCancellationRequested) await OpenParasolidAsync(data, name, openSignal, sourcePath);
                return;
            }
            if (Files.IsStlFile(name))
            {
                var data = await File.ReadAllBytesAsync(path, openSignal);
                if (!openSignal.IsCancellationRequested) await OpenStlAsync(data, name, openSignal, sourcePath);
                return;
            }
            if (Files.IsStepFile(name))
            {
                if (size > LargeFileConfirmBytes)
                {
                    await OpenConvertedAsync(null, "step", name, openSignal, sourcePath: sourcePath, originPath: sourcePath, sourceBytes: (long)size);
                    return;
                }
                var bytes = await File.ReadAllBytesAsync(path, openSignal);
                if (openSignal.IsCancellationRequested) return;
                var stepText = Encoding.UTF8.GetString(bytes);
                await OpenConvertedAsync(stepText, "step", name, openSignal, DirectSource(path, bytes, stepText), sourcePath);
                return;
            }
            if (Files.IsIgesFile(name))
            {
                var text = await File.ReadAllTextAsync(path, Encoding.UTF8, openSignal);
                if (openSignal.IsCancellationRequested) return;
                var step = await ConvertIgesAsync(text, name, openSignal);
                if (step != null && !openSignal.IsCancellationRequested) await OpenConvertedAsync(step, "step", name, openSignal, originPath: sourcePath);
                return;
            }
            var partFile = Files.IsPartFile(name);
            var loc = partFile ? PartLocation.File(sourcePath) : null;
            var raw = await File.ReadAllBytesAsync(path, openSignal);
            if (openSignal.IsCancellationRequested) return;
            if (await OpenPartBytesAsync(raw, loc, Path.GetFileNameWithoutExtension(name), openSignal, sourcePath))
            {
                if (!partFile)
                {
                    _session.Store.Dirty = true;
                    SyncChrome();
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (OutOfMemoryException e)
        {
            AppLog.Error($"3D: not enough memory to open {path}.", e);
            if (!openSignal.IsCancellationRequested) ShowOutOfMemory(name);
        }
        catch (Exception e)
        {
            AppLog.Error($"Could not open 3D file: {path}", e);
            AddToast("error", "Could not open the file", e.Message);
        }
    }

    private async Task OpenLocationAsync(PartLocation loc, string? name, double? size = null, CancellationToken signal = default)
    {
        if (signal == default) signal = BeginOpen();
        if (signal.IsCancellationRequested) return;
        if (loc is { IsFile: true } && FindFileWindow(loc.Path) is { } already)
        {
            SwitchTo(already);
            return;
        }
        if (size is null && loc is { IsFile: true, Path: { } filePath })
        {
            try { size = new FileInfo(filePath).Length; }
            catch (Exception ex) { AppLog.Warn($"3D: file size could not be read for {filePath}.", ex); }
        }
        if (size is double sz && (TooLarge(sz) || MemoryTooSmall(sz, name ?? (loc.Path != null ? Path.GetFileName(loc.Path) : Loc.T("the part"))))) return;
        var loadTask = Files.LoadPart(loc);
        ThreeDToast? reading = null;
        if (await Task.WhenAny(loadTask, Task.Delay(600)) != loadTask)
        {
            reading = AddToast("info", null, Loc.F("Opening \"{0}\"...", name ?? Loc.T("the part")), null, 0);
        }
        LoadResult read;
        try
        {
            read = await loadTask;
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (OutOfMemoryException e)
        {
            AppLog.Error($"3D: not enough memory to open {name ?? loc.Path ?? loc.Id}.", e);
            ShowOutOfMemory(name ?? (loc.Path != null ? Path.GetFileName(loc.Path) : Loc.T("the part")));
            return;
        }
        catch (Exception e)
        {
            AppLog.Error($"Could not open 3D part: {name ?? loc.Path ?? loc.Id}", e);
            var missing = e is FileNotFoundException or DirectoryNotFoundException;
            if (missing)
            {
                Files.ForgetRecent(loc);
                try
                {
                    await Files.DeletePart(loc);
                }
                catch (Exception ex)
                {
                    AppLog.Warn("Could not delete the missing recent 3D part from local storage.", ex);
                }
            }
            AddToast("error", "Could not open the part",
                missing
                    ? Loc.F("\"{0}\" no longer exists. It may have been moved or deleted.", name ?? Loc.T("The part"))
                    : e.Message);
            return;
        }
        finally
        {
            if (reading != null) RemoveToast(reading);
        }
        if (signal.IsCancellationRequested) return;
        try
        {
            if (await OpenPartBytesAsync(read.Data, loc, name, signal))
                AppLog.Info($"Opened 3D part: {name ?? loc.Path ?? loc.Id}");
        }
        catch (OperationCanceledException)
        {
        }
        catch (OutOfMemoryException e)
        {
            AppLog.Error($"3D: not enough memory to open {name ?? loc.Path ?? loc.Id}.", e);
            if (!signal.IsCancellationRequested) ShowOutOfMemory(name ?? (loc.Path != null ? Path.GetFileName(loc.Path) : Loc.T("the part")));
        }
    }

    private void ClosePart()
    {
        if (_windows.Count > 1)
        {
            CloseWindow(_active);
            return;
        }
        if (_start.Visible) return;
        ResetToStartScreen();
    }

    // A saved part can hold an assembly STEP blob, and reading its product structure
    // is a second full kernel read: it belongs on a worker thread, while the viewport
    // keeps drawing the body that is still on screen.
    private async Task<bool> OpenPartBytesAsync(byte[] data, PartLocation? loc, string? name, CancellationToken signal = default,
        string? sourcePath = null)
    {
        if (loc is { IsFile: true } && FindFileWindow(loc.Path) is { } open)
        {
            SwitchTo(open);
            return true;
        }
        var doc = ParsePart(data);
        if (doc == null || signal.IsCancellationRequested) return false;
        var saved = await Task.Run(() => SavedStep(doc, signal), signal);
        if (signal.IsCancellationRequested) return false;
        if (loc is { IsFile: true } && FindFileWindow(loc.Path) is { } already)
        {
            SwitchTo(already);
            return true;
        }
        OpenDoc(CommitOpenTarget(), doc, loc, name, saved.Assembly, sourcePath, saved.Pmi, saved.PmiFeatureId);
        return true;
    }

    private void OpenDoc(PartWindow win, PartDocument doc, PartLocation? loc, string? name, AssemblyModel? assembly,
        string? sourcePath = null, PmiModel? pmi = null, string? pmiFeatureId = null)
    {
        if (!string.IsNullOrEmpty(name) && string.IsNullOrEmpty(doc.Name)) doc.Name = name;
        win.Parent = null;
        win.ParentLeafId = null;
        LoadPartDocument(win, doc, loc, assembly, sourcePath: sourcePath, pmi: pmi, pmiFeatureId: pmiFeatureId);
        if (loc != null) Files.RememberRecent(loc, doc.Name);
    }

    private sealed record SavedStepModel(AssemblyModel? Assembly, PmiModel? Pmi, string? PmiFeatureId);

    private static SavedStepModel SavedStep(PartDocument doc, CancellationToken cancel = default)
    {
        var imp = doc.Features.OfType<ImportFeature>().FirstOrDefault(f => f.Format == "step");
        if (imp?.Blob == null || !doc.Blobs.TryGetValue(imp.Blob, out var step)) return new SavedStepModel(null, null, null);
        var mayAssembly = AssemblyModel.MayContainAssembly(step);
        var mayPmi = StepPmi.MayContainPmi(step);
        if (mayAssembly)
        {
            try
            {
                var assembly = AssemblyModel.Read(step, null, null, cancel, withPmi: mayPmi);
                if (assembly != null) return new SavedStepModel(assembly, assembly.Pmi, assembly.Pmi == null ? null : imp.Id);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (OutOfMemoryException)
            {
                throw;
            }
            catch (Exception ex)
            {
                AppLog.Warn("Saved 3D assembly could not be read back; opening as a single part.", ex);
            }
        }
        if (!mayPmi) return new SavedStepModel(null, null, null);
        try
        {
            var pmi = StepPmi.Read(step, null, cancel);
            return pmi.IsEmpty ? new SavedStepModel(null, null, null) : new SavedStepModel(null, pmi, imp.Id);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (OutOfMemoryException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLog.Warn("Saved 3D PMI could not be read back.", ex);
            return new SavedStepModel(null, null, null);
        }
    }

    private async Task OpenSolidWorksAsync(byte[] data, string fileName, CancellationToken signal, string? originPath)
    {
        var step = await ConvertSolidWorksAsync(data, fileName, signal);
        if (step != null && !signal.IsCancellationRequested) await OpenConvertedAsync(step, "step", fileName, signal, originPath: originPath);
    }

    private async Task OpenParasolidAsync(byte[] data, string fileName, CancellationToken signal, string? originPath)
    {
        var step = await ConvertParasolidAsync(data, fileName, signal);
        if (step != null && !signal.IsCancellationRequested) await OpenConvertedAsync(step, "step", fileName, signal, originPath: originPath);
    }

    private async Task OpenStlAsync(byte[] data, string fileName, CancellationToken signal, string? originPath)
    {
        var mesh = await ConvertStlAsync(data, fileName, signal);
        if (mesh != null && !signal.IsCancellationRequested) await OpenConvertedAsync(mesh, "stl", fileName, signal, originPath: originPath);
    }

    private async Task OpenConvertedAsync(string? data, string format, string fileName, CancellationToken signal,
        string? sourcePath = null, string? originPath = null, long sourceBytes = 0)
    {
        var sourceBacked = data == null;
        var isBrep = format == "brep";
        var isMesh = format == "stl";
        var solidWorks = Files.IsSolidWorksFile(fileName);
        var parasolid = Files.IsParasolidFile(fileName);
        var iges = Files.IsIgesFile(fileName);
        var stl = Files.IsStlFile(fileName);
        if (sourceBacked)
        {
            if (format != "step" || string.IsNullOrWhiteSpace(sourcePath) || sourceBytes > MaxFileBytes)
            {
                AddToast("error", "Could not open the file", Loc.F("{0} is empty.", fileName));
                return;
            }
        }
        else if (string.IsNullOrWhiteSpace(data))
        {
            AddToast("error", "Could not open the file", Loc.F("{0} is empty.", fileName));
            return;
        }
        string? err = null;
        Exception? error = null;
        AssemblyModel? assembly = null;
        PmiModel? pmi = null;
        Sh? checkedShape = null;
        var canceled = false;
        var outOfMemory = false;
        using var readCts = CancellationTokenSource.CreateLinkedTokenSource(signal);
        var readToken = readCts.Token;
        var reportRead = BeginReadNotice(fileName, readCts, out var endRead);
        var quality = _settings.Quality;
        PartWindow? previewWindow = null;
        var previewVersion = 0;
        var created = false;
        var reading = true;
        void Preview(AssemblyModel.DisplayPreview cached) => Post(() =>
        {
            if (!reading || IsDisposed || readToken.IsCancellationRequested || quality != _settings.Quality || _rebuildBusy) return;
            var previous = _active;
            previewWindow = CommitOpenTarget();
            created = !ReferenceEquals(previous, previewWindow);
            previewVersion = previewWindow.DocumentVersion;
            previewWindow.SourcePath = originPath;
            _viewport.ShowCache(cached);
            RefreshWindowBar();
        });
        try
        {
            err = await Task.Run((Func<string?>)(() =>
            {
                var token = readToken;
                token.ThrowIfCancellationRequested();
                // An assembly is an XCAF read on its own; a plain STEP read first would
                // parse the whole file a second time before the build discards it.
                if (!isBrep && !isMesh)
                {
                    var mayAssembly = sourceBacked ? AssemblyModel.MayContainAssemblyFile(sourcePath!, token) : AssemblyModel.MayContainAssembly(data);
                    var mayPmi = sourceBacked ? StepPmi.MayContainPmiFile(sourcePath!, token) : StepPmi.MayContainPmi(data);
                    if (mayAssembly)
                    {
                        try
                        {
                            var cacheRoot = Environment.GetEnvironmentVariable("BKCad_DATA") ??
                                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BkCad");
                            var cacheDir = originPath != null && Files.IsStepFile(fileName) && Path.IsPathFullyQualified(cacheRoot)
                                ? Path.Combine(cacheRoot, "Cache", "StepMeshes") : null;
                            void Report(ReadStage stage, double fraction)
                            {
                                reportRead(stage, fraction);
                                if (stage == ReadStage.Transferring && fraction == 0 && (sourceBacked || data!.Length >= 5_000_000))
                                    Post(() => { if (!IsDisposed && !token.IsCancellationRequested) _viewport.Renderer.RequestGpuWarmup(); });
                            }
                            assembly = AssemblyModel.Read(sourceBacked ? null : data, sourcePath, null, token, Report, cacheDir, quality, Preview, mayPmi);
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
                        {
                            AppLog.Warn($"3D: assembly probe failed for {fileName}; reading as a single part.", ex);
                            assembly = null;
                        }
                        if (assembly != null)
                        {
                            pmi = assembly.Pmi;
                            return null;
                        }
                    }
                    if (mayPmi)
                    {
                        // The PMI-only XCAF read parses the file a second time; only files
                        // carrying graphical annotation entities pay for it.
                        try
                        {
                            var read = StepPmi.Read(sourceBacked ? null : data, sourcePath, token);
                            if (!read.IsEmpty) pmi = read;
                        }
                        catch (OperationCanceledException) { throw; }
                        catch (OutOfMemoryException) { throw; }
                        catch (Exception ex)
                        {
                            AppLog.Warn($"3D: PMI could not be read for {fileName}.", ex);
                        }
                    }
                }
                token.ThrowIfCancellationRequested();
                if (isBrep) return ModelBuilder.CheckBrep(data!, token);
                if (isMesh) return Stl.CheckMesh(data!);
                try
                {
                    var watch = Stopwatch.StartNew();
                    checkedShape = ModelBuilder.CheckStepShape(sourceBacked ? null : data, sourcePath, null, token, reportRead);
                    watch.Stop();
                    AppLog.Info($"3D CheckStepShape: {fileName} in {watch.ElapsedMilliseconds} ms");
                    return null;
                }
                catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
                {
                    return ModelBuilder.ErrorText(ex);
                }
            }));
        }
        catch (OperationCanceledException)
        {
            canceled = true;
        }
        catch (OutOfMemoryException e)
        {
            outOfMemory = true;
            error = e;
            AppLog.Error($"3D: not enough memory to open {fileName}.", e);
        }
        catch (Exception e)
        {
            error = e;
            err = e.Message;
        }
        finally
        {
            reading = false;
            endRead();
            if (!IsDisposed && previewWindow != null && !Changed(previewWindow, previewVersion) &&
                (readToken.IsCancellationRequested || err != null || outOfMemory || canceled))
            {
                previewWindow.SourcePath = null;
                if (created && _windows.Count > 1 && (previewWindow != _active || _openRequest?.Token == signal))
                    CloseWindow(previewWindow);
                else if (previewWindow == _active && _viewport.ShowingCache && _openRequest?.Token == signal)
                {
                    _viewport.ClearModel();
                    _viewport.SetLoading(false);
                    ShowStartCard();
                }
            }
        }
        if (signal.IsCancellationRequested) return;
        if (readToken.IsCancellationRequested) canceled = true;
        if (outOfMemory)
        {
            ShowOutOfMemory(fileName);
            return;
        }
        if (canceled)
        {
            AddToast("info", null, Loc.F("Reading {0} was cancelled.", fileName), null, 3000);
            return;
        }
        if (err != null)
        {
            if (error != null) AppLog.Error($"Could not open 3D file: {fileName}", error);
            else AppLog.Error($"Could not open 3D file: {fileName}: {err}");
            AddToast("error",
                solidWorks ? "Could not open the SolidWorks part"
                : parasolid ? "Could not open the Parasolid file"
                : iges ? "Could not open the IGES file"
                : stl ? "Could not open the STL file" : "Could not open the STEP file",
                err);
            return;
        }
        if (previewWindow != null && (Changed(previewWindow, previewVersion) || previewWindow != _active)) return;
        var win = previewWindow ?? CommitOpenTarget();
        var baseName = Files.SafeName(Path.GetFileNameWithoutExtension(fileName));
        var doc = Document.NewDocument(baseName.Length > 0 ? baseName : "Part1", ParseUnits(_settings.DefaultUnits));
        doc.Material = Materials.DefaultImportMaterial();
        var blobId = NewBlobId(doc);
        if (!sourceBacked) doc.Blobs[blobId] = data!;
        var feature = new ImportFeature
        {
            Id = Document.AllocateId(doc),
            Name = Features.DefaultName(doc, FeatureType.import),
            Format = format,
            Blob = blobId,
            FileName = fileName,
            SourcePath = sourceBacked ? sourcePath : null,
        };
        doc.Features.Add(feature);
        win.Parent = null;
        win.ParentLeafId = null;
        var prepared = assembly == null && format == "step";
        LoadPartDocument(win, doc, null, assembly, sourcePath: originPath,
            preparedBlob: prepared ? blobId : null, preparedShape: prepared ? checkedShape : null,
            keepView: previewWindow != null && assembly != null && _viewport.ShowingCache,
            pmi: pmi, pmiFeatureId: pmi == null ? null : feature.Id);
        _session.Store.Dirty = true;
        SyncChrome();
        AppLog.Info($"Opened 3D file: {fileName} ({(assembly != null ? "assembly" : "part")})");
        AddToast("success", null,
            solidWorks
                ? Loc.F("Opened {0}. SolidWorks feature history is not included: the part is one solid body to build on.", fileName)
                : parasolid
                    ? Loc.F("Opened {0}. Parasolid feature history is not included: the part is one solid body to build on.", fileName)
                    : stl
                        ? Loc.F("Opened {0}. STL carries a mesh only: it is opened as one body to view and measure.", fileName)
                        : assembly != null
                            ? Loc.F("Opened {0} as an assembly.", fileName)
                            : Loc.F("Opened {0} as a new part.", fileName),
            null, solidWorks || parasolid || stl ? 7000 : null);
    }

    // A reading notice for a kernel read: OCCT reports parse and transfer
    // progress from the worker thread; the toast appears once the read has run
    // long enough to notice and carries a Cancel action with the elapsed time.
    private Action<ReadStage, double> BeginReadNotice(string fileName, CancellationTokenSource request, out Action end)
    {
        ThreeDToast? toast = null;
        var finished = false;
        var watch = Stopwatch.StartNew();
        var stage = ReadStage.Parsing;
        var pct = -1;
        var clock = new System.Windows.Forms.Timer { Interval = 250 };
        string Text()
        {
            var text = Loc.F("Reading {0}...", fileName) + " · " + Loc.T(stage == ReadStage.Parsing ? "Parsing" : "Transferring");
            if (pct > 0) text += $" {pct}%";
            var secs = (int)watch.Elapsed.TotalSeconds;
            if (secs >= 1) text += " · " + Loc.F("Elapsed {0} s", secs);
            return text;
        }
        void Update()
        {
            if (finished || IsDisposed) return;
            if (toast == null && watch.ElapsedMilliseconds < 250) return;
            var text = Text();
            if (toast == null)
            {
                toast = AddToast("info", null, text, new List<(string Label, Action Run, bool Primary)>
                {
                    (Loc.T("Cancel"), () => request.Cancel(), false),
                }, 0);
            }
            else if (toast.Message != text)
            {
                toast.Message = text;
                _viewport?.Invalidate();
            }
        }
        clock.Tick += (_, _) => Update();
        clock.Start();
        void Report(ReadStage nextStage, double fraction)
        {
            if (finished || IsDisposed) return;
            Post(() =>
            {
                if (finished || IsDisposed) return;
                if (nextStage != stage)
                {
                    stage = nextStage;
                    pct = -1;
                }
                var next = fraction >= 1 ? 100 : (int)Math.Floor(Math.Clamp(fraction, 0, 1) * 100);
                if (next <= pct) return;
                pct = next;
                Update();
            });
        }
        end = () =>
        {
            finished = true;
            clock.Stop();
            clock.Dispose();
            RemoveToast(toast);
        };
        return Report;
    }

    private async Task<string?> ConvertSolidWorksAsync(byte[] data, string fileName, CancellationToken signal = default)
    {
        if (TooLarge(data.Length)) return null;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(signal);
        var done = AddToast("info", null, Loc.F("Reading {0}...", fileName),
            new List<(string Label, Action Run, bool Primary)> { (Loc.T("Cancel"), () => cts.Cancel(), false) }, 0);
        Task<SolidWorksImport>? task = null;
        try
        {
            task = Task.Run(() => Sldprt.SolidWorksToStep(data, fileName));
            var r = await task.WaitAsync(cts.Token);
            if (signal.IsCancellationRequested) return null;
            if (r.Skipped > 0)
                AddToast("warning", null, r.Skipped == 1
                    ? Loc.F("{0} face of {1} could not be converted, so the body may not be a closed solid.", r.Skipped, fileName)
                    : Loc.F("{0} faces of {1} could not be converted, so the body may not be a closed solid.", r.Skipped, fileName), null, 9000);
            return r.Step;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            ObserveFault(task);
            if (!signal.IsCancellationRequested) AddToast("info", null, Loc.F("Reading {0} was cancelled.", fileName), null, 3000);
            return null;
        }
        catch (OutOfMemoryException)
        {
            throw;
        }
        catch (Exception e)
        {
            AppLog.Error($"3D: could not convert SolidWorks file {fileName}.", e);
            AddToast("error", "Could not open the SolidWorks file", e.Message);
            return null;
        }
        finally
        {
            RemoveToast(done);
        }
    }

    private static void ObserveFault(Task? task)
    {
        if (task == null) return;
        _ = task.ContinueWith(t => _ = t.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private async Task<string?> ConvertParasolidAsync(byte[] data, string fileName, CancellationToken signal = default)
    {
        if (TooLarge(data.Length)) return null;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(signal);
        var done = AddToast("info", null, Loc.F("Reading {0}...", fileName),
            new List<(string Label, Action Run, bool Primary)> { (Loc.T("Cancel"), () => cts.Cancel(), false) }, 0);
        Task<ParasolidImport>? task = null;
        try
        {
            var watch = Stopwatch.StartNew();
            task = Task.Run(() => Parasolid.XtToStep(data, fileName));
            var r = await task.WaitAsync(cts.Token);
            watch.Stop();
            if (signal.IsCancellationRequested) return null;
            AppLog.Info($"3D XtToStep: {fileName} in {watch.ElapsedMilliseconds} ms");
            if (r.Skipped > 0)
                AddToast("warning", null, r.Skipped == 1
                    ? Loc.F("{0} face of {1} could not be converted, so the body may not be a closed solid.", r.Skipped, fileName)
                    : Loc.F("{0} faces of {1} could not be converted, so the body may not be a closed solid.", r.Skipped, fileName), null, 9000);
            return r.Step;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            ObserveFault(task);
            if (!signal.IsCancellationRequested) AddToast("info", null, Loc.F("Reading {0} was cancelled.", fileName), null, 3000);
            return null;
        }
        catch (OutOfMemoryException)
        {
            throw;
        }
        catch (Exception e)
        {
            AppLog.Error($"3D: could not convert Parasolid file {fileName}.", e);
            AddToast("error", "Could not open the Parasolid file", e.Message);
            return null;
        }
        finally
        {
            RemoveToast(done);
        }
    }

    private async Task<string?> ConvertIgesAsync(string text, string fileName, CancellationToken signal = default)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            AddToast("error", "Could not read the IGES file", Loc.F("{0} is empty.", fileName));
            return null;
        }
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(signal);
        var done = AddToast("info", null, Loc.F("Reading {0}...", fileName),
            new List<(string Label, Action Run, bool Primary)> { (Loc.T("Cancel"), () => cts.Cancel(), false) }, 0);
        Task<IgesImport>? task = null;
        try
        {
            task = Task.Run(() => Iges.Import(text, Path.GetFileNameWithoutExtension(fileName)));
            var r = await task.WaitAsync(cts.Token);
            if (signal.IsCancellationRequested) return null;
            var warning = IgesWarning(r, fileName);
            if (warning != null) AddToast("warning", null, warning, null, 9000);
            return r.Step;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            ObserveFault(task);
            if (!signal.IsCancellationRequested) AddToast("info", null, Loc.F("Reading {0} was cancelled.", fileName), null, 3000);
            return null;
        }
        catch (OutOfMemoryException)
        {
            throw;
        }
        catch (Exception e)
        {
            AppLog.Error($"3D: could not convert IGES file {fileName}.", e);
            AddToast("error", "Could not read the IGES file", e.Message);
            return null;
        }
        finally
        {
            RemoveToast(done);
        }
    }

    private static string? IgesWarning(IgesImport r, string fileName)
    {
        var notes = new List<string>();
        if (r.Skipped > 0)
            notes.Add(r.Skipped == 1
                ? Loc.F("{0} surface of {1} could not be read.", r.Skipped, fileName)
                : Loc.F("{0} surfaces of {1} could not be read.", r.Skipped, fileName));
        if (r.Sheets > 0)
            notes.Add(r.Solids > 0
                ? Loc.F("Some surfaces of {0} do not close into a solid, so they are imported as surfaces.", fileName)
                : Loc.F("The surfaces of {0} do not close into a solid, so they are imported as surfaces.", fileName));
        return notes.Count > 0 ? string.Join(" ", notes) : null;
    }

    private async Task<string?> ConvertStlAsync(byte[] data, string fileName, CancellationToken signal = default)
    {
        if (TooLarge(data.Length)) return null;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(signal);
        var done = AddToast("info", null, Loc.F("Reading {0}...", fileName),
            new List<(string Label, Action Run, bool Primary)> { (Loc.T("Cancel"), () => cts.Cancel(), false) }, 0);
        Task<StlImport>? task = null;
        try
        {
            task = Task.Run(() => Stl.Import(data));
            var r = await task.WaitAsync(cts.Token);
            if (signal.IsCancellationRequested) return null;
            var warning = StlWarning(r, fileName);
            if (warning != null) AddToast("warning", null, warning, null, 9000);
            return r.Mesh;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            ObserveFault(task);
            if (!signal.IsCancellationRequested) AddToast("info", null, Loc.F("Reading {0} was cancelled.", fileName), null, 3000);
            return null;
        }
        catch (OutOfMemoryException)
        {
            throw;
        }
        catch (Exception e)
        {
            AppLog.Error($"3D: could not convert STL file {fileName}.", e);
            AddToast("error", "Could not open the STL file", e.Message);
            return null;
        }
        finally
        {
            RemoveToast(done);
        }
    }

    private static string? StlWarning(StlImport r, string fileName)
    {
        var notes = new List<string>();
        if (r.Skipped > 0)
            notes.Add(r.Skipped == 1
                ? Loc.F("{0} degenerate facet of {1} was ignored.", r.Skipped, fileName)
                : Loc.F("{0} degenerate facets of {1} were ignored.", r.Skipped, fileName));
        if (r.Sheets > 0)
            notes.Add(r.Solids > 0
                ? Loc.F("Some of the mesh of {0} is not closed, so it is imported as surfaces.", fileName)
                : Loc.F("The mesh of {0} is not closed, so it is imported as a surface.", fileName));
        return notes.Count > 0 ? string.Join(" ", notes) : null;
    }

    // STEP and IGES files over 60 MB ask first; every format stops at 200 MB.
    private const double LargeFileConfirmBytes = 60_000_000;
    private const double MaxFileBytes = 200_000_000;
    private const double MemoryBytesPerFileByte = 8;
    private const double MemoryBaseBytes = 64_000_000;

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);

    internal static long AvailableMemoryBytes()
    {
        try
        {
            var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
            if (!GlobalMemoryStatusEx(ref status)) return long.MaxValue;
            return (long)Math.Min(status.AvailPhys, status.AvailPageFile);
        }
        catch (Exception e)
        {
            AppLog.Warn("3D: could not read available memory.", e);
            return long.MaxValue;
        }
    }

    internal static bool NeedsMoreMemory(double fileBytes, long availableBytes)
    {
        if (fileBytes <= 0) return false;
        var needed = fileBytes * MemoryBytesPerFileByte + MemoryBaseBytes;
        return availableBytes < needed;
    }

    private bool MemoryTooSmall(double size, string fileName)
    {
        var available = AvailableMemoryBytes();
        if (!NeedsMoreMemory(size, available)) return false;
        var neededMb = (long)Math.Ceiling((size * MemoryBytesPerFileByte + MemoryBaseBytes) / 1_000_000);
        var availableMb = (long)Math.Floor(Math.Max(0, available) / 1_000_000.0);
        MessageBox.Show(_host,
            Loc.F("This file needs about {0} MB of memory, but only {1} MB is available. Close some programs to free memory, or use more professional 3D software for a file this large.", neededMb, availableMb),
            Loc.T("Not enough memory"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
        return true;
    }

    private void ShowOutOfMemory(string fileName)
    {
        MessageBox.Show(_host,
            Loc.F("There is not enough memory to open {0}. Close some programs to free memory, or use more professional 3D software for a file this large.", fileName),
            Loc.T("Not enough memory"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private bool TooLarge(double size)
    {
        if (size <= MaxFileBytes) return false;
        var mb = (long)Math.Ceiling(size / 1_000_000);
        MessageBox.Show(_host,
            Loc.F("This file is {0} MB, over the 200 MB limit, so it cannot be opened. Consider using more professional 3D software for a file this large.", mb),
            Loc.T("File too large"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
        return true;
    }

    private bool ConfirmLargeFile(double size, string fileName)
    {
        if (size <= LargeFileConfirmBytes || (!Files.IsStepFile(fileName) && !Files.IsIgesFile(fileName))) return true;
        var mb = (long)Math.Ceiling(size / 1_000_000);
        var answer = MessageBox.Show(_host,
            Loc.F("This file is {0} MB. Opening a file over 60 MB may take a long time and use a lot of memory. Continue?", mb),
            Loc.T("Large file"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
        return answer == DialogResult.Yes;
    }

    private static string NewBlobId(PartDocument doc)
    {
        var buf = new byte[16];
        while (true)
        {
            RandomNumberGenerator.Fill(buf);
            var id = "b" + Convert.ToHexString(buf).ToLowerInvariant();
            if (!doc.Blobs.ContainsKey(id)) return id;
        }
    }

    private void MarkSaved(PartWindow win, int revision)
    {
        if (revision == win.Revision) win.Session.Store.Dirty = false;
        win.Session.Store.Emit("saved");
    }

    internal async Task<bool> SaveAsync()
    {
        var win = _active;
        var docVersion = win.DocumentVersion;
        if (win.QueuedSave is { } q && q.Version == docVersion) return await q.Task;
        var task = SaveCoreAsync(win, docVersion);
        win.QueuedSave = (docVersion, task);
        try
        {
            return await task;
        }
        finally
        {
            if (win.QueuedSave is { } cur && cur.Version == docVersion && ReferenceEquals(cur.Task, task)) win.QueuedSave = null;
        }
    }

    private bool AskSavePath(string title, string? currentPath, string suggestedName, out string path)
    {
        path = "";
        using var dlg = new SaveFileDialog
        {
            Title = Loc.T(title),
            Filter = Loc.T("3D part (*.bk3d)|*.bk3d|All files (*.*)|*.*"),
            DefaultExt = "bk3d",
            AddExtension = true,
            OverwritePrompt = true,
            RestoreDirectory = true,
        };
        if (!string.IsNullOrEmpty(currentPath))
        {
            var dir = Path.GetDirectoryName(currentPath);
            if (!string.IsNullOrEmpty(dir)) dlg.InitialDirectory = dir;
            dlg.FileName = Path.GetFileName(currentPath);
        }
        else
        {
            dlg.FileName = Files.SafeName(suggestedName) + Files.EXT;
        }
        if (dlg.ShowDialog(_host) != DialogResult.OK) return false;
        path = Path.GetFullPath(dlg.FileName);
        return true;
    }

    private async Task<bool> SaveCoreAsync(PartWindow win, int docVersion)
    {
        if (docVersion != win.DocumentVersion || !_windows.Contains(win)) return false;
        var loc = win.Location;
        var needsPath = loc == null || !loc.IsFile;
        if (needsPath)
        {
            if (!AskSavePath("Save", null, win.Session.Store.Doc.Name, out var path)) return false;
            if (docVersion != win.DocumentVersion) return false;
            loc = PartLocation.File(path);
        }
        return await WritePartAsync(win, loc!, docVersion, renameToFile: needsPath);
    }

    private static async Task MaterializeSourcesAsync(PartDocument doc, List<string> added)
    {
        var pending = new List<(string Blob, string Text)>();
        foreach (var f in doc.Features.OfType<ImportFeature>())
        {
            if (string.IsNullOrEmpty(f.SourcePath) || string.IsNullOrEmpty(f.Blob)) continue;
            if (doc.Blobs.TryGetValue(f.Blob, out var existing) && !string.IsNullOrEmpty(existing)) continue;
            if (added.Contains(f.Blob)) continue;
            try
            {
                if (!File.Exists(f.SourcePath))
                    throw new FileNotFoundException("missing", f.SourcePath);
                var text = await File.ReadAllTextAsync(f.SourcePath, Encoding.UTF8);
                pending.Add((f.Blob, text));
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                throw new FeatureError(Loc.F("The source STEP file {0} is no longer available, so the part cannot be saved.", f.SourcePath));
            }
        }
        foreach (var (blob, text) in pending)
        {
            doc.Blobs[blob] = text;
            added.Add(blob);
        }
    }

    private static void MaterializeSources(PartDocument doc, List<string> added)
    {
        foreach (var f in doc.Features.OfType<ImportFeature>())
        {
            if (string.IsNullOrEmpty(f.SourcePath) || string.IsNullOrEmpty(f.Blob)) continue;
            if (doc.Blobs.TryGetValue(f.Blob, out var existing) && !string.IsNullOrEmpty(existing)) continue;
            if (added.Contains(f.Blob)) continue;
            try
            {
                if (!File.Exists(f.SourcePath))
                    throw new FileNotFoundException("missing", f.SourcePath);
                var text = File.ReadAllText(f.SourcePath, Encoding.UTF8);
                doc.Blobs[f.Blob] = text;
                added.Add(f.Blob);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                throw new FeatureError(Loc.F("The source STEP file {0} is no longer available, so the part cannot be saved.", f.SourcePath));
            }
        }
    }

    private async Task<bool> WritePartAsync(PartWindow win, PartLocation loc, int docVersion, bool renameToFile)
    {
        var doc = win.Session.Store.Doc;
        var revision = win.Revision;
        var stem = Files.SafeName(Path.GetFileNameWithoutExtension(loc.Path!));
        var rename = renameToFile && stem.Length > 0 && doc.Name != stem;
        var materialized = new List<string>();
        try
        {
            await MaterializeSourcesAsync(doc, materialized);
            var data = Document.SerializePart(doc, rename ? stem : null);
            foreach (var key in materialized) doc.Blobs.Remove(key);
            materialized.Clear();
            var saved = await Files.SavePart(loc, rename ? stem : doc.Name, data);
            if (!_windows.Contains(win)) return true;
            if (docVersion != win.DocumentVersion) return true;
            win.Location = saved.Location;
            var unchanged = revision == win.Revision;
            if (rename) win.Session.Store.Change(Loc.T("Rename part"), d => d.Name = stem);
            MarkSaved(win, unchanged ? win.Revision : revision);
            AddToast("success", null, Loc.F("Saved to {0}", saved.Location.Path!), null, 2500);
            return true;
        }
        catch (Exception e)
        {
            AppLog.Error("3D: save failed.", e);
            var actions = new List<(string Label, Action Run, bool Primary)>
            {
                (Loc.T("Download a copy"), () => { _ = ExportAsAsync("part"); }, false),
            };
            if (e is UnauthorizedAccessException)
                actions.Insert(0, (Loc.T("Save As..."), () => { _ = SaveAsAsync(); }, false));
            AddToast("error", "Could not save", e.Message, actions, 15000);
            return false;
        }
        finally
        {
            foreach (var key in materialized) doc.Blobs.Remove(key);
        }
    }

    internal async Task SaveAsAsync()
    {
        var win = _active;
        var docVersion = win.DocumentVersion;
        var current = win.Location?.IsFile == true ? win.Location.Path : null;
        if (!AskSavePath("Save As", current, win.Session.Store.Doc.Name, out var path)) return;
        if (docVersion != win.DocumentVersion || !_windows.Contains(win)) return;
        await WritePartAsync(win, PartLocation.File(path), docVersion, renameToFile: true);
    }

    internal Task RenameAsync(string? given = null)
    {
        var win = _active;
        var docVersion = win.DocumentVersion;
        var name = given ?? ThreeDDialog.Prompt(_host, Loc.T("Rename part"), Loc.T("Part name"), win.Session.Store.Doc.Name,
            v => string.IsNullOrWhiteSpace(v) ? Loc.T("Enter a name") : null);
        if (name == null || docVersion != win.DocumentVersion || !_windows.Contains(win)) return Task.CompletedTask;
        var clean = Files.SafeName(name);
        if (win.Session.Store.Doc.Name != clean)
            win.Session.Store.Change(Loc.T("Rename part"), d => d.Name = clean);
        return Task.CompletedTask;
    }

    internal Task ExportAsAsync(string format)
    {
        var win = _active;
        var docVersion = win.DocumentVersion;
        var name = Files.SafeName(win.Session.Store.Doc.Name);
        if (format == "part")
        {
            using var partDlg = new SaveFileDialog
            {
                FileName = name + Files.EXT,
                Filter = Loc.T("3D part (*.bk3d)|*.bk3d|All files (*.*)|*.*"),
            };
            if (partDlg.ShowDialog(_host) != DialogResult.OK) return Task.CompletedTask;
            var doc = win.Session.Store.Doc;
            var materialized = new List<string>();
            try
            {
                MaterializeSources(doc, materialized);
                File.WriteAllBytes(partDlg.FileName, Document.SerializePart(doc));
            }
            catch (Exception e)
            {
                AppLog.Error("Could not export 3D part.", e);
                AddToast("error", "Export failed", e.Message);
            }
            finally
            {
                foreach (var key in materialized) doc.Blobs.Remove(key);
            }
            return Task.CompletedTask;
        }
        if (format != "step" && format != "iges" && format != "stl") return Task.CompletedTask;
        try
        {
            if (docVersion != win.DocumentVersion || !_windows.Contains(win)) return Task.CompletedTask;
            if (win.Session.Bbox == null)
            {
                AddToast("warning", null, "There is no geometry to export yet.");
                return Task.CompletedTask;
            }
            var ext = format == "iges" ? "igs" : format;
            using var dlg = new SaveFileDialog
            {
                FileName = name + "." + ext,
                Filter = format switch
                {
                    "step" => Loc.T("STEP (*.step;*.stp)|*.step;*.stp|All files (*.*)|*.*"),
                    "iges" => Loc.T("IGES (*.igs;*.iges)|*.igs;*.iges|All files (*.*)|*.*"),
                    _ => Loc.T("STL (*.stl)|*.stl|All files (*.*)|*.*"),
                },
            };
            if (dlg.ShowDialog(_host) != DialogResult.OK) return Task.CompletedTask;
            if (docVersion != win.DocumentVersion) return Task.CompletedTask;
            byte[] data = format == "step" ? win.Session.ExportStep(win.Session.Store.Doc.Name)
                : format == "iges" ? win.Session.ExportIges(win.Session.Store.Doc.Name)
                : win.Session.ExportStl(Math.Max(1, _settings.Quality));
            if (docVersion != win.DocumentVersion) return Task.CompletedTask;
            File.WriteAllBytes(dlg.FileName, data);
        }
        catch (Exception e)
        {
            AppLog.Error($"3D: export as {format} failed.", e);
            if (docVersion == win.DocumentVersion) AddToast("error", "Export failed", e.Message);
        }
        return Task.CompletedTask;
    }

    /// <summary>Imports a STEP, IGES, SolidWorks, Parasolid or STL file as a body feature in the current part.</summary>
    private async Task ImportAsync()
    {
        var win = _active;
        var docVersion = win.DocumentVersion;
        using var dlg = new OpenFileDialog
        {
            Filter = Loc.T("Models|*.step;*.stp;*.igs;*.iges;*.sldprt;*.x_t;*.stl|All files (*.*)|*.*"),
        };
        if (dlg.ShowDialog(_host) != DialogResult.OK) return;
        var path = dlg.FileName;
        var name = Path.GetFileName(path);
        if (Changed(win, docVersion)) return;
        // Any file can be picked (All Files): only models are imported.
        if (!Files.IsStepFile(name) && !Files.IsIgesFile(name) && !Files.IsSolidWorksFile(name) &&
            !Files.IsParasolidFile(name) && !Files.IsStlFile(name))
        {
            var part = Files.IsPartFile(name);
            AddToast("error", "Import failed",
                Loc.F("{0} is not a STEP file (.step, .stp), an IGES file (.igs, .iges), a SolidWorks part (.sldprt), a Parasolid text file (.x_t) or an STL file (.stl).", name) +
                (part ? Loc.T(" To work on a part file, open it with Open.") : ""), null, 8000);
            return;
        }
        double size;
        try
        {
            size = new FileInfo(path).Length;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"3D: file size could not be read for {path}.", ex);
            size = 0;
        }
        if (TooLarge(size) || MemoryTooSmall(size, name) || !ConfirmLargeFile(size, name)) return;
        var signal = BeginImport();
        try
        {
            if (signal.IsCancellationRequested) return;
            if (Files.IsSolidWorksFile(name))
            {
                var data = await File.ReadAllBytesAsync(path, signal);
                if (Changed(win, docVersion) || signal.IsCancellationRequested) return;
                var step = await ConvertSolidWorksAsync(data, name, signal);
                if (step != null && !Changed(win, docVersion) && !signal.IsCancellationRequested) await ImportConvertedAsync(win, step, name, "step", signal);
                return;
            }
            if (Files.IsParasolidFile(name))
            {
                var data = await File.ReadAllBytesAsync(path, signal);
                if (Changed(win, docVersion) || signal.IsCancellationRequested) return;
                var step = await ConvertParasolidAsync(data, name, signal);
                if (step != null && !Changed(win, docVersion) && !signal.IsCancellationRequested) await ImportConvertedAsync(win, step, name, "step", signal);
                return;
            }
            if (Files.IsStlFile(name))
            {
                var data = await File.ReadAllBytesAsync(path, signal);
                if (Changed(win, docVersion) || signal.IsCancellationRequested) return;
                var mesh = await ConvertStlAsync(data, name, signal);
                if (mesh != null && !Changed(win, docVersion) && !signal.IsCancellationRequested) await ImportConvertedAsync(win, mesh, name, "stl", signal);
                return;
            }
            if (Files.IsStepFile(name) && size > LargeFileConfirmBytes)
            {
                await ImportConvertedAsync(win, null, name, "step", signal, sourcePath: Path.GetFullPath(path), sourceBytes: (long)size);
                return;
            }
            var text = await File.ReadAllTextAsync(path, Encoding.UTF8, signal);
            if (Changed(win, docVersion) || signal.IsCancellationRequested) return;
            if (Files.IsIgesFile(name))
            {
                var step = await ConvertIgesAsync(text, name, signal);
                if (step != null && !Changed(win, docVersion) && !signal.IsCancellationRequested) await ImportConvertedAsync(win, step, name, "step", signal);
                return;
            }
            await ImportConvertedAsync(win, text, name, "step", signal);
        }
        catch (OperationCanceledException)
        {
        }
        catch (OutOfMemoryException e)
        {
            AppLog.Error($"3D: not enough memory to import {name}.", e);
            if (!Changed(win, docVersion) && !signal.IsCancellationRequested) ShowOutOfMemory(name);
        }
        catch (Exception e)
        {
            AppLog.Error("3D: import failed.", e);
            if (!Changed(win, docVersion) && !signal.IsCancellationRequested) AddToast("error", "Import failed", e.Message);
        }
    }

    private async Task ImportConvertedAsync(PartWindow win, string? text, string fileName, string format, CancellationToken signal = default,
        string? sourcePath = null, long sourceBytes = 0)
    {
        var docVersion = win.DocumentVersion;
        var sourceBacked = text == null;
        if (sourceBacked)
        {
            if (format != "step" || string.IsNullOrWhiteSpace(sourcePath) || sourceBytes > MaxFileBytes)
            {
                AddToast("error", "Import failed", Loc.F("{0} is empty.", fileName));
                return;
            }
        }
        else
        {
            if (format != "brep" && format != "stl" && TooLarge(text!.Length)) return;
            if (string.IsNullOrWhiteSpace(text))
            {
                AddToast("error", "Import failed", Loc.F("{0} is empty.", fileName));
                return;
            }
        }
        string? err = null;
        Exception? error = null;
        Sh? checkedShape = null;
        PmiModel? pmi = null;
        var canceled = false;
        var outOfMemory = false;
        using var readCts = CancellationTokenSource.CreateLinkedTokenSource(signal);
        var readToken = readCts.Token;
        var reportRead = BeginReadNotice(fileName, readCts, out var endRead);
        try
        {
            err = await Task.Run((Func<string?>)(() =>
            {
                var token = readToken;
                token.ThrowIfCancellationRequested();
                if (format == "brep") return ModelBuilder.CheckBrep(text!, token);
                if (format == "stl") return Stl.CheckMesh(text!);
                try
                {
                    var watch = Stopwatch.StartNew();
                    checkedShape = ModelBuilder.CheckStepShape(sourceBacked ? null : text, sourcePath, null, token, reportRead);
                    watch.Stop();
                    AppLog.Info($"3D CheckStepShape: {fileName} in {watch.ElapsedMilliseconds} ms");
                    var mayPmi = sourceBacked ? StepPmi.MayContainPmiFile(sourcePath!, token) : StepPmi.MayContainPmi(text);
                    if (mayPmi)
                    {
                        try
                        {
                            var read = StepPmi.Read(sourceBacked ? null : text, sourcePath, token);
                            if (!read.IsEmpty) pmi = read;
                        }
                        catch (OperationCanceledException) { throw; }
                        catch (OutOfMemoryException) { throw; }
                        catch (Exception ex)
                        {
                            AppLog.Warn($"3D: PMI could not be read for {fileName}.", ex);
                        }
                    }
                    return null;
                }
                catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
                {
                    return ModelBuilder.ErrorText(ex);
                }
            }));
        }
        catch (OperationCanceledException)
        {
            canceled = true;
        }
        catch (OutOfMemoryException e)
        {
            outOfMemory = true;
            error = e;
            AppLog.Error($"3D: not enough memory to import {fileName}.", e);
        }
        catch (Exception e)
        {
            error = e;
            err = e.Message;
        }
        finally
        {
            endRead();
        }
        if (signal.IsCancellationRequested || Changed(win, docVersion)) return;
        if (outOfMemory)
        {
            ShowOutOfMemory(fileName);
            return;
        }
        if (canceled)
        {
            AddToast("info", null, Loc.F("Reading {0} was cancelled.", fileName), null, 3000);
            return;
        }
        if (err != null)
        {
            if (error != null) AppLog.Error($"3D: imported {format} data for {fileName} could not be read.", error);
            AddToast("error", "Import failed", err);
            return;
        }
        var doc = win.Session.Store.Doc;
        var blobId = NewBlobId(doc);
        var id = win.Session.Store.NextId("f");
        if (!sourceBacked) doc.Blobs[blobId] = text!;
        var f = new ImportFeature
        {
            Id = id,
            Name = Features.DefaultName(doc, FeatureType.import),
            Format = format,
            Blob = blobId,
            FileName = fileName,
            SourcePath = sourceBacked ? sourcePath : null,
        };
        if (format == "step" && checkedShape != null) win.Session.PrepareImport(blobId, checkedShape);
        InsertFeature(win, f);
        if (pmi != null)
        {
            win.Session.Pmi = pmi;
            win.Session.PmiFeatureId = f.Id;
        }
        if (ReferenceEquals(win, _active) && docVersion == win.DocumentVersion) _viewport.ZoomToFit();
        AddToast("success", null, Loc.F("Imported {0}", fileName));
    }

    private void SetPartUnits(UnitSystem units)
    {
        if (units == _session.Store.Doc.Units) return;
        _session.Store.Change(Loc.T("Units"), d => Document.ChangeUnits(d, units));
        Invalidate();
    }
}
